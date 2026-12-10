// Makes an empty PostgreSQL database for one server of the browser tests, dropping the one a run before left under that name.
// Usage: node state-database.mjs <Npgsql connection string of a login that may create databases> <database>
import pg from 'pg'

const [admin, name] = process.argv.slice(2)
if (!admin || !/^[a-z0-9_]+$/.test(name ?? '')) throw new Error('Usage: node state-database.mjs <admin connection> <database: lower-case letters, digits and _>')
const parts = Object.fromEntries(admin.split(';').filter(Boolean).map((p) => [p.slice(0, p.indexOf('=')).trim().toLowerCase(), p.slice(p.indexOf('=') + 1)]))
const client = new pg.Client({
  host: parts.host ?? parts.server ?? 'localhost',
  port: Number(parts.port ?? 5432),
  user: parts.username ?? parts['user id'] ?? parts.user ?? 'postgres',
  password: parts.password,
  database: parts.database ?? 'postgres',
})
await client.connect()
try {
  await client.query(`DROP DATABASE IF EXISTS "${name}" WITH (FORCE)`)
  await client.query(`CREATE DATABASE "${name}"`)
} finally {
  await client.end()
}
