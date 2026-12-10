import { execFileSync } from 'node:child_process'
import fs from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

// Every server these stories start keeps its state in a PostgreSQL database of its own: a service's state is on SQL Server or PostgreSQL, and two
// servers of one kind on one database would be one group. The database is made empty here and named in the server's settings file, so the server
// and every command run on its folder reach it. The password stays out of the file: the connection names DBDATAKIT_TEST_E2E_STATE_PASSWORD.
// Design: Shared/src/DbDataKit.State/README.md#choosing-an-engine

/** The PostgreSQL the databases are made on: an Npgsql connection string of a login that may create databases (CI starts one). */
export const stateAdmin = process.env.DBDATAKIT_TEST_E2E_PG ?? process.env.DBDATAKIT_TEST_POSTGRES

const passwordVariable = 'DBDATAKIT_TEST_E2E_STATE_PASSWORD'
const parts = (connection: string) => Object.fromEntries(connection.split(';').filter(Boolean).map((p) => [p.slice(0, p.indexOf('=')).trim().toLowerCase(), p.slice(p.indexOf('=') + 1)]))
if (stateAdmin) process.env[passwordVariable] = parts(stateAdmin).password ?? ''

function admin(): string {
  if (!stateAdmin) throw new Error('The browser tests keep each server\'s state in PostgreSQL: set DBDATAKIT_TEST_E2E_PG (or DBDATAKIT_TEST_POSTGRES) to an Npgsql connection string of a login that may create databases.')
  return stateAdmin
}

const databaseOf = (name: string) => `ddk_e2e_${name.toLowerCase().replace(/[^a-z0-9]+/g, '_')}`

/** Makes the empty database `ddk_e2e_<name>` and returns the `state:` section of a settings file that names it. */
export function stateSection(name: string): string {
  const database = databaseOf(name)
  execFileSync(process.execPath, [path.join(path.dirname(fileURLToPath(import.meta.url)), 'state-database.mjs'), admin(), database], { stdio: 'inherit' })
  const p = parts(admin())
  const connection = `Host=${p.host ?? p.server ?? 'localhost'};Port=${p.port ?? 5432};Username=${p.username ?? p['user id'] ?? p.user ?? 'postgres'};Database=${database};Password=env:${passwordVariable}`
  return `state:\n  engine: postgres\n  connection: '${connection}'\n`
}

/** Makes the database of one server and adds its `state:` section to the server's settings file (made when there is none). */
export function useStateDatabase(settingsFile: string, name: string): void {
  fs.mkdirSync(path.dirname(settingsFile), { recursive: true })
  const before = fs.existsSync(settingsFile) ? fs.readFileSync(settingsFile, 'utf8') : ''
  fs.writeFileSync(settingsFile, `${before}${before && !before.endsWith('\n') ? '\n' : ''}${stateSection(name)}`)
}

/** The settings file of a server's folder: the console's `settings.yaml`, the Gateway's `config/server.yaml`, the others' `server.yaml`. */
export const settingsFileOf = {
  console: (directory: string) => path.join(directory, 'settings.yaml'),
  gateway: (directory: string) => path.join(directory, 'config', 'server.yaml'),
  server: (directory: string) => path.join(directory, 'server.yaml'),
}

/** What `pg.Client` needs to reach the state database of the server named `name`, for a story that writes into it directly. */
export function stateClientConfig(name: string) {
  const p = parts(admin())
  return { host: p.host ?? p.server ?? 'localhost', port: Number(p.port ?? 5432), user: p.username ?? p['user id'] ?? p.user ?? 'postgres', password: p.password, database: databaseOf(name) }
}
