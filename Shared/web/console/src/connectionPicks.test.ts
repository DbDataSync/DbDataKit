import { describe, expect, it } from 'vitest'
import { PRODUCT, parseYaml } from '@dbdatakit/shell'
import type { InstanceSummary } from './api'
import { ENGINE_FORMS, fieldOptions, formOfText, shown, withField, type FormField } from './connectionForms'
import { loadPicks, testServers, type PickSources } from './connectionPicks'

const server = (id: string, name: string, product: string): InstanceSummary =>
  ({ id, name, url: `https://${name}:7800`, product, version: '1', apiVersion: 1, reachable: true, ready: true, problem: null, joinedAt: null })

const instances = [
  server('r1', 'plant', PRODUCT.runner),
  server('g1', 'edge', PRODUCT.gateway),
  server('p1', 'winsrv01', PRODUCT.proxyX64),
  server('p2', 'winsrv01-x32', PRODUCT.proxyX32),
  server('w1', 'studio', PRODUCT.workspace),
]

// what the relay answers for each server: the Runner and the Gateway hold accounts, each proxy publishes sources; the Workspace is never asked
const from: PickSources = {
  kerberosAccounts: async (id) => {
    if (id === 'r1') return [{ name: 'etl' }, { name: 'reports' }]
    if (id === 'g1') return [{ name: 'etl' }, { name: 'bi' }]
    throw new Error(`asked ${id} for accounts`)
  },
  sources: async (id) => {
    if (id === 'p1') return { sources: [{ name: 'sales' }, { name: 'erp' }] }
    if (id === 'p2') return { sources: [{ name: 'legacy' }] }
    throw new Error(`asked ${id} for sources`)
  },
}

const SQLSERVER = `schema: connection/2
name: sales
engine: sqlserver
address:
  host: sql01.example.com
  database: Sales
auth:
  mode: integrated
`

const ODBC = `schema: connection/2
name: budget
engine: odbc
connection_string: "Driver={ODBC Driver 18 for SQL Server};Server=sql01"
auth:
  mode: sql
  user: reader
  password_secret: vault:corp/db/budget#password
`

const field = (engine: string, key: string): FormField => ENGINE_FORMS[engine].fields.find((f) => f.path.join('.') === key)!

describe('the lists the connection form picks from', () => {
  it('reads the accounts of every Runner and Gateway once, the joined proxies by name and each proxy\'s sources', async () => {
    const picks = await loadPicks(instances, from)
    expect(picks.kerberosAccounts).toEqual(['bi', 'etl', 'reports'])
    expect(picks.proxies).toEqual(['winsrv01', 'winsrv01-x32'])
    expect(picks.sources).toEqual({ winsrv01: ['erp', 'sales'], 'winsrv01-x32': ['legacy'] })
    expect(testServers(instances).map((i) => i.name)).toEqual(['plant'])
  })

  it('leaves out a server that does not answer', async () => {
    const picks = await loadPicks(instances, { ...from, kerberosAccounts: async (id) => { if (id === 'g1') throw new Error('down'); return [{ name: 'etl' }] } })
    expect(picks.kerberosAccounts).toEqual(['etl'])
  })

  it('the form of a SQL Server connection that signs in with a Kerberos account offers the accounts the Runner and Gateway hold', async () => {
    const picks = await loadPicks(instances, from)
    const form = formOfText(SQLSERVER)!
    expect(form).toBe(ENGINE_FORMS.sqlserver)
    const account = field('sqlserver', 'auth.kerberos_account')
    expect(shown(SQLSERVER, account)).toBe(true)
    expect(fieldOptions(SQLSERVER, account, picks)).toEqual(['bi', 'etl', 'reports'])
    const yaml = withField(SQLSERVER, form, account, 'etl', {})
    expect((parseYaml(yaml).value as { auth: { kerberos_account: string } }).auth.kerberos_account).toBe('etl')
    // a sql login shows a user and a password reference and no account
    const sql = withField(yaml, form, field('sqlserver', 'auth.mode'), 'sql', {})
    expect(shown(sql, account)).toBe(false)
    expect(shown(sql, field('sqlserver', 'auth.password_secret'))).toBe(true)
    // with no list known the account is typed
    expect(fieldOptions(SQLSERVER, account, {})).toBeNull()
  })

  it('the form of a PostgreSQL connection offers the accounts too', async () => {
    const picks = await loadPicks(instances, from)
    const pg = SQLSERVER.replace('engine: sqlserver', 'engine: postgres')
    expect(formOfText(pg)).toBe(ENGINE_FORMS.postgres)
    expect(fieldOptions(pg, field('postgres', 'auth.kerberos_account'), picks)).toEqual(['bi', 'etl', 'reports'])
  })

  it('the form of an odbc connection offers the joined proxies and their sources, and hides the address, connection string and login while a proxy is set', async () => {
    const picks = await loadPicks(instances, from)
    const form = formOfText(ODBC)!
    const proxy = field('odbc', 'odbc_proxy.proxy')
    const source = field('odbc', 'odbc_proxy.source')
    const string = field('odbc', 'connection_string')
    const login = ['auth.mode', 'auth.user', 'auth.password_secret'].map((k) => field('odbc', k))
    expect(fieldOptions(ODBC, proxy, picks)).toEqual(['winsrv01', 'winsrv01-x32'])
    expect(shown(ODBC, source)).toBe(false)
    expect(shown(ODBC, string)).toBe(true)
    expect(login.every((f) => shown(ODBC, f))).toBe(true)

    // picking a proxy takes the connection string and the login out and makes the connection read-only, as the loader requires
    const through = withField(ODBC, form, proxy, 'winsrv01', {})
    const read = parseYaml(through).value as Record<string, unknown>
    expect(read.odbc_proxy).toEqual({ proxy: 'winsrv01' })
    expect(read.access).toBe('readonly')
    expect(read.connection_string).toBeUndefined()
    expect(read.auth).toBeUndefined()
    expect(shown(through, string)).toBe(false)
    expect(login.some((f) => shown(through, f))).toBe(false)

    // the sources offered are the ones of the proxy picked
    expect(shown(through, source)).toBe(true)
    expect(fieldOptions(through, source, picks)).toEqual(['erp', 'sales'])
    const other = withField(through, form, proxy, 'winsrv01-x32', {})
    expect(fieldOptions(other, source, picks)).toEqual(['legacy'])
    const done = withField(other, form, source, 'legacy', {})
    expect((parseYaml(done).value as { odbc_proxy: unknown }).odbc_proxy).toEqual({ proxy: 'winsrv01-x32', source: 'legacy' })
  })

  it('a SQL Server connection picks its database from the ones Test listed, keeping the one the file names', () => {
    const database = field('sqlserver', 'address.database')
    expect(fieldOptions(SQLSERVER, database, {})).toBeNull()
    expect(fieldOptions(SQLSERVER, database, { databases: ['Budget', 'Sales'] })).toEqual(['Budget', 'Sales'])
    expect(fieldOptions(SQLSERVER, database, { databases: ['Budget'] })).toEqual(['Sales', 'Budget'])
    const picked = withField(SQLSERVER, ENGINE_FORMS.sqlserver, database, 'Budget', {})
    expect((parseYaml(picked).value as { address: { database: string } }).address.database).toBe('Budget')
  })

  it('a file of an outside kind keeps its kind\'s form, and one with neither a kind nor an engine has none', () => {
    expect(formOfText('schema: connection/2\nkind: sftp\nname: drop\n')).not.toBeNull()
    expect(formOfText('schema: connection/2\nname: x\n')).toBeNull()
    expect(formOfText('schema: connection/2\nname: x\nengine: db2\n')).toBeNull()
  })
})
