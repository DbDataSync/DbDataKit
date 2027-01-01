import { describe, expect, it } from 'vitest'
import type { DeployRecord } from './deploys'
import { projectReferences, referencesIn, secretRows, secretTargets, type RunnerOverview, type SecretsOverview } from './projectSecrets'
import { PRODUCT } from '@dbdatakit/shell'

const deploy = (over: Partial<DeployRecord>): DeployRecord => ({
  id: 'd', workspace_server: 'ws-1', workspace: 'plant', project: 'plant', draft: 'ws', build: 'b', item: 'plant', kind: 'sync', target: 'r-1', target_name: 'runners-eu', product: 'runner', route: 'x',
  name: 'plant', channel: 'prod', version: 3, mode: 'serve', signature: null, deployed_by: 'ana', deployed_at: '2026-12-01T10:00:00Z', outcome: 'ok', error: null, ...over,
})

const overview = (held: string[], references: { reference: string; used_by: string[] }[]): SecretsOverview => ({
  product: typeof PRODUCT.runner, provider: 'runner-store',
  secrets: held.map((name) => ({ name, reference: `secret:${name}`, updated: null, used_by: [] })),
  references: references.map((r) => ({ ...r, kind: r.reference.split(':')[0]!, status: 'present' })),
  missing: [], unused: [],
})

describe('the references of a draft', () => {
  it('reads each reference with its line, from a value, a connection string and a list; a comment names none', () => {
    const text = [
      '# password_secret: secret:not-this-one',
      'auth:',
      '  password_secret: secret:dbdatakit:sync:connection:source-db',
      "connection_string: 'Server=db;User Id=sync;Password=secret:dbdatakit:sync:connection:erp;'",
      '  key: "env:SFTP_KEY"',
      '  blob: dpapi:AQAAANCMnd8BFdERjHoAwE',
      '  note: the word secret: alone is not one',
    ].join('\n')
    expect(referencesIn('config/connections/a.yaml', text)).toEqual([
      { file: 'config/connections/a.yaml', line: 3, kind: 'secret', reference: 'secret:dbdatakit:sync:connection:source-db' },
      { file: 'config/connections/a.yaml', line: 4, kind: 'secret', reference: 'secret:dbdatakit:sync:connection:erp' },
      { file: 'config/connections/a.yaml', line: 5, kind: 'env', reference: 'env:SFTP_KEY' },
      { file: 'config/connections/a.yaml', line: 6, kind: 'dpapi', reference: 'dpapi:<blob>' },
    ])
  })

  it('lists each reference once with every place, from definitions only (not rendered output or docs)', () => {
    const refs = projectReferences([
      { path: 'config/connections/a.yaml', text: 'password_secret: secret:x' },
      { path: 'config/connections/b.yml', text: 'a: 1\npassword_secret: secret:x' },
      { path: 'README.md', text: 'password_secret: secret:y' },
      { path: 'rendered/sqlserver/loads.yml', text: 'password_secret: secret:z' },
      { path: 'config/connections/c.yaml', text: undefined },
    ])
    expect(refs).toEqual([{ reference: 'secret:x', kind: 'secret', places: [{ file: 'config/connections/a.yaml', line: 1 }, { file: 'config/connections/b.yml', line: 2 }] }])
  })
})

describe('the overview of a project with three references', () => {
  const refs = projectReferences([
    { path: 'config/connections/source-db.yaml', text: 'password_secret: secret:dbdatakit:sync:connection:source-db' },
    { path: 'config/connections/target-db.yaml', text: 'password_secret: secret:dbdatakit:sync:connection:target-db' },
    { path: 'config/connections/files.yaml', text: 'key_secret: env:SFTP_KEY' },
  ])

  it('says per Runner and channel where each is bound and whether the Runner holds it, the missing one first', () => {
    const targets = secretTargets([
      deploy({ id: 'd3', channel: 'prod' }),
      deploy({ id: 'd2', channel: 'prod' }),                                // an older deploy of the same place is not listed twice
      deploy({ id: 'd1', outcome: 'refused' as string, channel: 'test' }),  // a refused deploy put nothing there
      deploy({ id: 'd0', product: 'gateway', channel: 'prod' }),            // nor does one to a Gateway
    ])
    expect(targets).toEqual([{ runner: 'r-1', runnerName: 'runners-eu', package: 'plant', channel: 'prod' }])
    const overviews: RunnerOverview[] = [{
      runner: 'r-1', problem: null,
      overview: overview(['dbdatakit:sync:connection:source-db'], [
        { reference: 'secret:dbdatakit:sync:connection:source-db', used_by: ['plant/orders', 'other/x'] },
        { reference: 'env:SFTP_KEY', used_by: ['plant/files'] },
      ]),
    }]
    const rows = secretRows(refs, targets, overviews)
    expect(rows.map((r) => [r.reference, r.state, r.bindings.map((b) => [b.channel, b.usedBy.join('|'), b.state])])).toEqual([
      ['secret:dbdatakit:sync:connection:target-db', 'missing', [['prod', '', 'missing']]],
      ['env:SFTP_KEY', 'outside', [['prod', 'plant/files', 'outside']]],
      ['secret:dbdatakit:sync:connection:source-db', 'present', [['prod', 'plant/orders', 'present']]],
    ])
  })

  it('says a Runner that did not answer is not known, and a project never deployed is not deployed', () => {
    const targets = secretTargets([deploy({})])
    const unknown = secretRows(refs, targets, [{ runner: 'r-1', overview: null, problem: 'This needs the admin role.' }])
    expect(unknown.every((r) => r.state === 'unknown' && r.bindings[0]!.problem === 'This needs the admin role.')).toBe(true)
    expect(secretRows(refs, [], []).every((r) => r.state === 'undeployed' && r.bindings.length === 0)).toBe(true)
  })
})
