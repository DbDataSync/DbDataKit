import { request } from '@dbdatakit/shell'
import type { Diagnostic } from './agents'

/** The kinds of connection the console keeps: an API, a model provider, a mail server, the file servers and object stores, the vaults, and a database, which a channel binding on a Runner puts in a project's slot. A webhook is an `http` connection with a `webhook:` section. */
export const OUTSIDE_KINDS = ['http', 'model-provider', 'smtp', 'sftp', 'scp', 'ftps', 'smb', 's3', 'azure-blob', 'report-catalog', 'openbao', 'hashicorp-vault', 'azure-key-vault', 'database'] as const
export type OutsideKind = (typeof OUTSIDE_KINDS)[number]

export const KIND_LABEL: Record<string, string> = { database: 'database', http: 'API (http)', 'model-provider': 'model provider', smtp: 'mail server (smtp)', sftp: 'file server (SFTP)', scp: 'file server (SCP)', ftps: 'file server (FTPS)', smb: 'Windows share (SMB)', s3: 'object storage (S3)', 'azure-blob': 'object storage (Azure Blob)', 'report-catalog': 'report server (SSRS, Power BI)', openbao: 'vault (OpenBao)', 'hashicorp-vault': 'vault (HashiCorp Vault)', 'azure-key-vault': 'vault (Azure Key Vault)' }

/** What each kind is, in a sentence the new-connection form shows. */
export const KIND_MEANING: Record<OutsideKind, string> = {
  http: 'An HTTP API: an address and how to sign in to it (an API key, basic, OAuth 2 client credentials or a client certificate).',
  'model-provider': 'A model an agent can use: its provider, the models it allows with their prices, and the key as a secret reference.',
  sftp: 'A file server reached over SSH: list, read and write files. The server is pinned by its host key (a changed key is refused by name); sign in with a private key kept as a secret, or a password.',
  scp: 'A file server reached over SSH with SCP: read and write one file at a time (SCP cannot list; use SFTP for that). Pinned by host key like SFTP.',
  ftps: 'A file server reached over FTP with TLS. Pin its certificate by SHA-256 (or give its authority); a certificate that is neither is refused by name.',
  smb: 'A Windows file share (SMB): list, read and write files as the Windows identity of the process that runs the work (Kerberos, no secret). Works on a Windows host only; name the server by its DNS name.',
  s3: 'Amazon S3 or any server that speaks its API (MinIO, Ceph): a bucket, an optional folder, and the access key id and secret access key (the secret kept as a secret). A missing object is a permanent failure.',
  'azure-blob': 'Azure Blob Storage: a container, an optional folder, and the account key or a SAS token kept as a secret. A missing blob is a permanent failure.',
  'report-catalog': 'An external report server, SQL Server Reporting Services or Power BI Report Server: the address of its web portal and how the catalog is read: a Windows sign-in (NTLM or Negotiate) with a user and a password held as a secret, or as the account the service runs as (integrated, no password in the file), or basic, an API key, OAuth 2 or a certificate. The report catalog lists its reports beside our own.',
  openbao: 'An OpenBao vault the suite reads secrets from: a secret of any connection can then be written vault:<this name>/<path>#<field>. Each service signs in with its own suite certificate, to a node whose certificate names the zone; the console reads no value from it.',
  'hashicorp-vault': 'A HashiCorp Vault your organisation runs (the same API as OpenBao): a secret of any connection can then be written vault:<this name>/<path>#<field>. Each service signs in with its own suite certificate, through the vault\'s cert method; the console reads no value from it.',
  'azure-key-vault': 'An Azure Key Vault: a secret of any connection can then be written vault:<this name>/<secret name>. Services sign in with the managed identity of the Azure machine they run on; the console reads no value from it.',
  database: 'A database: the engine, the server and the one database, and its login. A Runner\'s channel binding fills a project\'s slot with it. The login\'s password is a secret reference the Runner or Gateway that uses the connection reads; Test opens it on a Runner.',
  smtp: 'A mail server that delivery channels send mail through: its host, how the connection is protected (STARTTLS or TLS), the sender address and the login as a secret reference.',
}

/** What a person can start from: a kind, or a webhook (an `http` connection with a `webhook:` section) of one of the formats delivery channels send. */
export interface NewChoice { id: string; label: string; kind: OutsideKind; flavor?: string; meaning: string }

export const NEW_CHOICES: NewChoice[] = [
  { id: 'http', label: KIND_LABEL.http, kind: 'http', meaning: KIND_MEANING.http },
  { id: 'model-provider', label: KIND_LABEL['model-provider'], kind: 'model-provider', meaning: KIND_MEANING['model-provider'] },
  { id: 'smtp', label: KIND_LABEL.smtp, kind: 'smtp', meaning: KIND_MEANING.smtp },
  { id: 'sftp', label: KIND_LABEL.sftp, kind: 'sftp', meaning: KIND_MEANING.sftp },
  { id: 'scp', label: KIND_LABEL.scp, kind: 'scp', meaning: KIND_MEANING.scp },
  { id: 'ftps', label: KIND_LABEL.ftps, kind: 'ftps', meaning: KIND_MEANING.ftps },
  { id: 'smb', label: KIND_LABEL.smb, kind: 'smb', meaning: KIND_MEANING.smb },
  { id: 's3', label: KIND_LABEL.s3, kind: 's3', meaning: KIND_MEANING.s3 },
  { id: 'azure-blob', label: KIND_LABEL['azure-blob'], kind: 'azure-blob', meaning: KIND_MEANING['azure-blob'] },
  { id: 'report-catalog', label: KIND_LABEL['report-catalog'], kind: 'report-catalog', meaning: KIND_MEANING['report-catalog'] },
  { id: 'openbao', label: KIND_LABEL.openbao, kind: 'openbao', meaning: KIND_MEANING.openbao },
  { id: 'hashicorp-vault', label: KIND_LABEL['hashicorp-vault'], kind: 'hashicorp-vault', meaning: KIND_MEANING['hashicorp-vault'] },
  { id: 'azure-key-vault', label: KIND_LABEL['azure-key-vault'], kind: 'azure-key-vault', meaning: KIND_MEANING['azure-key-vault'] },
  { id: 'database-sqlserver', label: 'database: SQL Server', kind: 'database', flavor: 'sqlserver', meaning: KIND_MEANING.database },
  { id: 'database-postgres', label: 'database: PostgreSQL', kind: 'database', flavor: 'postgres', meaning: KIND_MEANING.database },
  { id: 'database-mysql', label: 'database: MySQL', kind: 'database', flavor: 'mysql', meaning: KIND_MEANING.database },
  { id: 'database-mariadb', label: 'database: MariaDB', kind: 'database', flavor: 'mariadb', meaning: KIND_MEANING.database },
  { id: 'database-oracle', label: 'database: Oracle', kind: 'database', flavor: 'oracle', meaning: KIND_MEANING.database },
  { id: 'database-odbc', label: 'database: through an ODBC proxy', kind: 'database', flavor: 'odbc', meaning: 'A source an ODBC proxy reads with a Windows-only or 32-bit driver: pick the joined proxy and one of its sources. The proxy holds the driver and the login, and only reads.' },
  { id: 'slack', label: 'webhook: Slack', kind: 'http', flavor: 'slack', meaning: 'A Slack incoming webhook (Block Kit). Its address carries a token: paste it once and only the template stays in the file.' },
  { id: 'teams', label: 'webhook: Teams', kind: 'http', flavor: 'teams', meaning: 'A Teams Workflows webhook (Adaptive Card). The flow and the signature in its address are secret parts: paste the address once.' },
  { id: 'oauth', label: 'API: OAuth 2 consent', kind: 'http', flavor: 'oauth', meaning: 'An API that a person signs in to once (OAuth 2 authorization code): press Authorize, give consent at the provider, and the refresh token is kept as a secret; the connection then refreshes its own access tokens.' },
  { id: 'signed', label: 'webhook: signed', kind: 'http', flavor: 'signed', meaning: 'A generic webhook, a JSON document signed with HMAC-SHA256 and a timestamp with a secret you share with the receiver.' },
]

export const SIGN_IN_LABEL: Record<string, string> = {
  none: 'no sign-in', api_key: 'API key', basic: 'user and password', oauth2_client_credentials: 'OAuth 2 client credentials', oauth2_authorization_code: 'OAuth 2 consent (authorization code)', client_certificate: 'client certificate', ssh_key: 'SSH private key', kerberos: 'Windows sign-in (Kerberos)', windows: 'Windows sign-in (NTLM or Negotiate, user and password)', integrated: 'Windows sign-in as the service account (integrated)', access_key: 'access key (AWS Signature V4)', shared_key: 'account key (Shared Key)', sas_token: 'SAS token', signed_webhook: 'signed webhook (HMAC)',
}

/** What a typed secret is called on the screen, by the field it is kept under; the name of a placeholder of the address is its own label. */
export const SECRET_LABEL: Record<string, string> = { key: 'API key', password: 'Password', client_secret: 'Client secret', certificate: 'Certificate (PKCS#12, Base64)', certificate_password: 'Certificate password', private_key: 'SSH private key (OpenSSH or PEM text)', passphrase: 'Private key passphrase', refresh_token: 'Refresh token (kept by Authorize; type one only if the provider gave it to you)' }

export const secretLabel = (field: string, path = ''): string => SECRET_LABEL[field] ?? (path.startsWith('endpoint_secrets.') ? `Secret part {${field}} of the address` : path === 'endpoint' ? 'The whole address (a secret)' : field)

/** One secret a connection names: where the reference is written, the reference (never a value) and whether it can be read now. */
/** One secret a connection names; `keptHere` is true when the reference is the one the console keeps a typed value under (the server decides). */
export interface ConnectionSecret { field: string; path: string; reference: string; available: boolean; problem: string | null; keptHere: boolean }

export interface OutsideConnection {
  name: string
  file: string
  yaml: string
  kind: string | null
  endpoint: string | null
  signIn: string | null
  cloud: boolean | null
  secrets: ConnectionSecret[]
  diagnostics: Diagnostic[]
  /** For a connection that signs in with a person's consent (plan 27a IX03): whether it can sign in now, in words; absent for any other. */
  health?: ConnectionHealth | null
  /** The hosts an API connection reaches besides its endpoint's (`hosts:` of the file); null when it reaches its endpoint's host alone. */
  hosts?: HttpHosts | null
  /** True for an open connection (`hosts.extra: ["*"]`), labelled "Reaches any host". */
  reachesAnyHost?: boolean
  /** The reference the console keeps each sign-in secret of this connection under, by field, as the server makes it: what the form writes into the file. */
  secretReferences: SecretReferences
}

/** Sign-in secret field to the reference the console keeps it under (`password` to `secret:...`); the server's, never made here. */
export type SecretReferences = Record<string, string>

/** The `hosts:` section of an API connection: the extra hosts, the denied ones and the hosts the sign-in also goes to. */
export interface HttpHosts { extra: string[]; deny: string[]; signIn: string[] }

/** The label of an open connection. */
export const ANY_HOST_LABEL = 'Reaches any host'

/** The hosts a connection reaches besides its endpoint's, in one sentence, or null when it reaches its endpoint's host alone. An open connection is said by its label, not here. */
export function hostsSummary(c: OutsideConnection): string | null {
  const h = c.hosts
  if (!h) return null
  const extra = h.extra.filter((e) => e.trim() !== '*')
  if (extra.length === 0 && h.deny.length === 0 && h.signIn.length === 0 && !c.reachesAnyHost) return null
  const parts: string[] = []
  if (extra.length > 0) parts.push(`also reaches ${extra.join(', ')}`)
  if (h.deny.length > 0) parts.push(`never ${h.deny.join(', ')}`)
  parts.push(h.signIn.length > 0 ? `the sign-in also goes to ${h.signIn.join(', ')}` : 'the sign-in goes to the endpoint\'s host alone')
  return parts.join('; ')
}

/** Whether a connection that signs in with consent can sign in now; `ok: false` is unhealthy and the message says what a person does. */
export interface ConnectionHealth { ok: boolean; message: string; at: string }

/** What the console's callback sends the person back with after the provider's consent page (plan 27a IX03): the `?consent=ok|failed&connection=&message=` of the Connections address. */
export interface ConsentReturn { ok: boolean; connection: string; message: string }

export function consentReturn(search: string): ConsentReturn | null {
  const q = new URLSearchParams(search)
  const state = q.get('consent')
  return state === 'ok' || state === 'failed' ? { ok: state === 'ok', connection: q.get('connection') ?? '', message: q.get('message') ?? '' } : null
}

/** The kinds the Test button can try: an API, a mail server, a file server, and a database, on a Runner. A vault is not tried by the console: the services that read from it sign in, and Monitoring shows their links. */
export const canTest = (kind: string | null): boolean => kind === 'database' || kind === 'http' || kind === 'smtp' || kind === 'sftp' || kind === 'scp' || kind === 'ftps' || kind === 'smb' || kind === 's3' || kind === 'azure-blob' || kind === 'report-catalog'

/** Whether a connection signs in with a person's consent (so the screen shows Authorize and Disconnect). */
export const needsConsent = (c: Pick<OutsideConnection, 'signIn'>): boolean => c.signIn === 'oauth2_authorization_code'

/** What Test found (plan 27a IX02): whether the system was reached (null: not tried), whether it accepted the sign-in, a sentence that says what to do, and the failure's kind and whether a retry can help. Never a secret. */
export interface OutsideTest {
  ok: boolean; reached: boolean | null; signIn: string; message: string; kind: string | null; temporary: boolean; status: number | null; milliseconds: number
  /** For a database connection: the Runner it was tested on, how far it got (`connection`, `login`, `connect`), and the databases a SQL Server login can open there. */
  server?: string | null; step?: string | null; databases?: string[] | null
}

const json = (method: string, body?: unknown): RequestInit => ({ method, body: body === undefined ? undefined : JSON.stringify(body) })
const enc = encodeURIComponent

export const outsideApi = {
  list: () => request<{ kinds: string[]; connections: OutsideConnection[] }>('/api/outside-connections'),
  template: (kind: string, name: string, flavor?: string) => request<{ yaml: string; secretReferences: SecretReferences }>(`/api/outside-connections/template?kind=${enc(kind)}&name=${enc(name)}${flavor ? `&flavor=${enc(flavor)}` : ''}`),
  webhook: (name: string, body: { url: string; pathSegments?: number[]; queryKeys?: string[] }) => request<WebhookSplit>(`/api/outside-connections/${enc(name)}/webhook`, json('POST', body)),
  check: (name: string, yaml: string) => request<{ diagnostics: Diagnostic[] }>(`/api/outside-connections/${enc(name)}/check`, json('POST', { yaml })),
  save: (name: string, yaml: string) => request<{ diagnostics: Diagnostic[] }>(`/api/outside-connections/${enc(name)}`, json('PUT', { yaml })),
  remove: (name: string) => request<void>(`/api/outside-connections/${enc(name)}`, json('DELETE')),
  test: (name: string, server?: string) => request<OutsideTest>(`/api/outside-connections/${enc(name)}/test${server ? `?server=${enc(server)}` : ''}`, json('POST')),
  authorize: (name: string) => request<{ url: string; redirectUri: string }>(`/api/outside-connections/${enc(name)}/authorize`, json('POST')),
  revoke: (name: string) => request<{ ok: boolean; message: string }>(`/api/outside-connections/${enc(name)}/revoke`, json('POST')),
  setSecret: (name: string, field: string, value: string) => request<{ stored: boolean; reference: string }>(`/api/outside-connections/${enc(name)}/secrets/${enc(field)}`, json('PUT', { value })),
}

/** A connection's name: a letter first, then letters, digits, '-', '_' and '.', at most 64 (the shared connection format's rule). */
export const isConnectionName = (name: string): boolean => /^[A-Za-z][A-Za-z0-9_.-]{0,63}$/.test(name)

/** A pasted webhook address as the server split it: the service it recognised, the format it takes (null: none of ours), the template for the file and the references of the secret parts (never the parts). */
export interface WebhookSplit { detected: boolean; service: string; format: string | null; template: string; secrets: Record<string, string> }

/** What the person can mark as secret when the editor does not know the service: how many path segments the address has and the keys of its query. The values never come back. */
export interface WebhookChoices { pathSegments: number; queryKeys: string[] }

/** The file the editor writes for a split address: the template and the references of its parts, in the format the service takes (an unknown one is a signed webhook, whose key is then written by hand). */
export function webhookYaml(name: string, split: Pick<WebhookSplit, 'format' | 'template' | 'secrets'>): string {
  const lines = ['schema: connection/2', 'kind: http', `name: ${name}`, `endpoint: "${split.template}"`, 'endpoint_secrets:', ...Object.entries(split.secrets).map(([part, ref]) => `  ${part}: ${ref}`), 'webhook:', `  format: ${split.format ?? 'signed'}`]
  if (split.format === null) lines.push('# a signed webhook is signed with a secret you share with the receiver; add its reference:', '# sign_in: { method: signed_webhook, key_secret: secret:... }')
  return lines.join('\n') + '\n'
}

/** The sentence under a split: what was recognised, what stayed visible and which parts are secrets now. Never a part. */
export const splitSummary = (s: WebhookSplit): string =>
  `Recognised as ${s.service}${s.format ? ` (format ${s.format})` : ''}. The file keeps ${s.template}; ${Object.keys(s.secrets).map((p) => `{${p}}`).join(', ')} ${Object.keys(s.secrets).length === 1 ? 'is' : 'are'} kept as secret${Object.keys(s.secrets).length === 1 ? '' : 's'} in the console's secret store.`

/** The format a file says in its `webhook:` section, or null (what a mismatch with the recognised service is checked against). */
export const yamlWebhookFormat = (yaml: string): string | null => /^webhook:[ \t]*(?:\n[ \t]+format:[ \t]*(\w+)|\{[^}]*format:[ \t]*(\w+))/m.exec(yaml)?.slice(1).find((x) => x) ?? null

/** What the form can see of a pasted address for itself: the number of path segments and the query keys (what the person marks as secret when the service is unknown), or null when it is not an http or https address. */
export function webhookChoices(url: string): WebhookChoices | null {
  const m = /^https?:\/\/[^/?#]+(\/[^?#]*)?(?:\?([^#]*))?$/i.exec(url.trim())
  if (!m) return null
  return { pathSegments: (m[1] ?? '').split('/').filter((x) => x !== '').length, queryKeys: (m[2] ?? '').split('&').filter((x) => x !== '').map((p) => p.split('=')[0]) }
}

/** A line for the list: the address, how it signs in, and for a model provider whether it is a cloud or a local one. */
export function outsideDetail(c: OutsideConnection): string {
  if (c.kind === null) return 'the file does not read'
  const parts = [c.endpoint ?? 'no address', SIGN_IN_LABEL[c.signIn ?? 'none'] ?? c.signIn ?? 'no sign-in']
  if (c.cloud !== null) parts.push(c.cloud ? 'cloud' : 'local')
  return parts.join(', ')
}

/** The secrets a connection names that cannot be read now, as one sentence each; empty when all can. */
export const secretProblems = (c: OutsideConnection): string[] => c.secrets.filter((s) => !s.available).map((s) => s.problem ?? `${s.reference} is not set.`)

/** Whether the secret a reference names is one the console keeps for this connection (so a typed value can be kept here under it). */
/** The secrets typed as text of several lines (a private key): a text area where the others are one hidden line. */
export const MULTILINE_SECRETS: ReadonlySet<string> = new Set(['private_key'])


/** The diagnostics a refused save carries in its body, shown as a check shows them. */
export const refusedDiagnostics = (e: unknown): Diagnostic[] => (e as { body?: { diagnostics?: Diagnostic[] } } | null)?.body?.diagnostics ?? []

/** Test's answer in one line for the screen: the verdict, then whether the system was reached and what became of the sign-in. */
export function testSummary(t: OutsideTest): string {
  const reached = t.reached === null ? 'not reached or not tried' : t.reached ? 'reached' : 'not reached'
  const retry = t.ok ? '' : t.temporary ? ' A retry can help.' : t.kind ? ' A retry will not help.' : ''
  return `${t.ok ? 'Works' : 'Does not work'}: ${reached}, sign-in ${t.signIn}.${retry}`
}
