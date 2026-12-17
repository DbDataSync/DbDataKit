import { request } from '@dbdatakit/shell'

/** The products of the ODBC proxy's two programs, as each reports itself. */
export const ODBC_PROXY_PRODUCTS = ['dbdatakit-proxy-x64', 'dbdatakit-proxy-x32'] as const

export const isOdbcProxy = (product: string | null | undefined): boolean => ODBC_PROXY_PRODUCTS.includes(product as (typeof ODBC_PROXY_PRODUCTS)[number])

/** The drivers a proxy reads through, by its program: a source is read with drivers of the program's bitness. */
export const bitsOf = (product: string | null | undefined): string => (product === 'dbdatakit-proxy-x32' ? '32-bit' : '64-bit')

/** One login a source names: the reference and whether the proxy's store holds it. */
export interface ProxySourceLogin { reference: string; held: boolean }

/** A source as the proxy's `GET /api/v1/sources` lists it: the connection string with its references (never a value), whether it loads, and its logins. */
export interface ProxySource {
  name: string
  version: string
  connection_string: string | null
  valid: boolean
  problems: string[]
  logins: ProxySourceLogin[]
}

/** One line of the proxy's audit: a change a person made through a console, or a read a group made with its credential. */
export interface ProxyAuditEntry {
  at: string
  consoleId: string
  userId: string
  userName: string | null
  command: string
  target: string | null
  outcome: string
  tokenId: string
  detail: string | null
}

/** What a source's Test answered: the database's product and version, or the classified failure in words. */
export interface ProxyTestResult { ok: boolean; product?: string | null; version?: string | null; kind?: string; code?: string; message?: string }

/** The names a proxy keeps a source's login under in its own store, as a connection string writes it: `secret:dbdatakit:proxy:source:<name>`. */
export const loginReference = (source: string): string => `secret:dbdatakit:proxy:source:${source}`

/** A source's name: a letter, then letters, digits, `.`, `_` or `-`, at most 64 (the proxy checks it again). */
export const isSourceName = (name: string): boolean => /^[A-Za-z][A-Za-z0-9._-]{0,63}$/.test(name)

/** The references of a source's own logins its connection string names (`PWD=secret:dbdatakit:proxy:source:sales`, `...:sales:key`), in order, each once. */
export function loginsIn(source: string, connectionString: string): string[] {
  const prefix = loginReference(source)
  const found: string[] = []
  for (const part of connectionString.split(';')) {
    const at = part.indexOf('=')
    if (at < 0) continue
    const value = part.slice(at + 1).trim()
    if ((value === prefix || value.startsWith(prefix + ':')) && !found.includes(value)) found.push(value)
  }
  return found
}

/** The connection string with a password key for the source's login added, when it names none yet: what the form's "Add a password" does. */
export function withPasswordKey(source: string, connectionString: string): string {
  if (loginsIn(source, connectionString).length > 0) return connectionString
  const text = connectionString.trim()
  return `${text}${text === '' || text.endsWith(';') ? '' : ';'}PWD=${loginReference(source)}`
}

/** The body of a source's change: the connection string, the version it was read at (none for a new source), and the logins typed now (an empty one keeps what the proxy holds). */
export function writeBody(connectionString: string, version: string | null, logins: Record<string, string>): { connection_string: string; version?: string; logins?: Record<string, string> } {
  const typed = Object.fromEntries(Object.entries(logins).filter(([, value]) => value !== ''))
  return {
    connection_string: connectionString.trim(),
    ...(version ? { version } : {}),
    ...(Object.keys(typed).length > 0 ? { logins: typed } : {}),
  }
}

/** A line of the audit in words: who did what to which source, and how it ended. */
export function auditLine(entry: ProxyAuditEntry): string {
  const who = entry.command.startsWith('source.') && ['source.query', 'source.catalog', 'source.server-facts'].includes(entry.command)
    ? `group ${entry.userId}${entry.detail ? ` (${entry.detail})` : ''}`
    : entry.userName ?? entry.userId
  const what = entry.command.replace(/^source\./, '')
  return `${who}: ${what} of ${entry.target ?? 'the proxy'}, ${entry.outcome}`
}

const json = { 'Content-Type': 'application/json' }

/** The proxy's management calls, made through the console's relay as the signed-in person. */
export const proxyApi = {
  sources: (server: string) => request<{ sources: ProxySource[] }>(`/relay/${server}/api/v1/sources`),
  save: (server: string, name: string, connectionString: string, version: string | null, logins: Record<string, string>) =>
    request<ProxySource>(`/relay/${server}/api/v1/sources/${encodeURIComponent(name)}`, { method: 'PUT', headers: json, body: JSON.stringify(writeBody(connectionString, version, logins)) }),
  remove: (server: string, name: string) => request<void>(`/relay/${server}/api/v1/sources/${encodeURIComponent(name)}`, { method: 'DELETE' }),
  test: (server: string, name: string) => request<ProxyTestResult>(`/relay/${server}/api/v1/sources/${encodeURIComponent(name)}/test`, { method: 'POST' }),
  audit: (server: string, limit = 50) => request<{ entries: ProxyAuditEntry[] }>(`/relay/${server}/api/v1/audit?limit=${limit}`),
}
