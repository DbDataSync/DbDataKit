import { request, type OutboundConnectionProblem, type OutboundState } from '@dbdatakit/shell'
import type { LineageGraphDoc, LineageRunDoc } from '@dbdatakit/visuals'

/** A server this console manages, with how it answered when it was last asked. */
export interface InstanceSummary {
  id: string
  name: string
  url: string
  product: string | null
  version: string | null
  apiVersion: number | null
  reachable: boolean
  ready: boolean | null
  problem: string | null
  joinedAt: string | null
  /** The compatibility generation the server reported, or the one last recorded for it (plan 24a UC05); null when it states none. */
  generation?: number | null
  /** Set when the server is further from this console than N and N-1: how far apart they are and which side to upgrade. */
  outsideSupport?: string | null
  /** The server's suite certificates as the console issued them, and a warning when the newest is late for its renewal. */
  certificate?: CertificateSummary | null
  /** Each instance of the server's group, by address, the first that joined first: whether it answers, and whether the console calls the group there now. */
  instances?: GroupInstance[] | null
}

/** One instance of a server's group: its address, whether it answered, why not, and whether the console calls the group there now. */
export interface GroupInstance { url: string; reachable: boolean; problem: string | null; called: boolean }

/** One suite certificate the console issued to a server (any instance of its group). */
export interface IssuedCertificate { peer: string; issued: string; notAfter: string; revoked: boolean }

/** A server's suite certificates: when the newest ends and when it was issued, the ones that have not ended, and the warning when the newest is late for its renewal. */
export interface CertificateSummary {
  notAfter: string | null
  renewed: string | null
  issued: IssuedCertificate[]
  warning: string | null
}

/** The trust policy as the console holds it: the text of `trust-policy.yaml`, why it does not read when it does not, and the number of the policy last published. */
export interface TrustPolicyText {
  yaml: string
  problem: string | null
  sequence: number | null
  file: string
}

/** An OpenBao node of a zone: the machine whose host runs it, whether it votes, and whether that machine has joined the console. */
export interface ZoneNode {
  machine: string
  voter: boolean
  consoleMachine: boolean
  joined: boolean
}

/** A zone of the trust policy: its groups, the secrets it holds, the zones it copies to, where it keeps its secrets and its OpenBao nodes. */
export interface ZoneSummary {
  name: string
  groups: string[]
  secrets: string[]
  copyTo: string[]
  provider: string
  nodes: ZoneNode[]
}

/** The zones of the trust policy (the operation `zone list`), and why the policy file does not read when it does not. */
export interface ZoneList {
  zones: ZoneSummary[]
  problem: string | null
}

/** What one server said when the console asked for its lineage (plan 18, G09): how big its graph is, what it left out, or why it gave none. */
export interface LineageServer {
  server: string
  product: string | null
  nodes: number | null
  edges: number | null
  problems: string[]
  error: string | null
  at: string
}

/** What a block stops (plan 23a FQ16): the node whose check blocks, the checks, since when, and the nodes downstream of it. */
export interface LineageBlock {
  node: string
  name: string
  checks: string[]
  since: string | null
  stops: { id: string; name: string; kind: string; depth: number }[]
}

/** A node of the dependency graph (`LineageJson.WriteDefinitions`): a definition that runs, with the tables it reads and writes named as the graph names them, and what its runs are recorded under. */
export interface LineageDefinition {
  id: string
  project: string
  kind: string
  name: string
  /** A table's `columns`, or an entity model's `attributes`, by id. */
  reads: Record<string, { columns?: string[]; attributes?: string[] }>
  /** A table's columns with their types and its key, by id; an entity model has neither. */
  writes: Record<string, { columns?: Record<string, string>; key?: string[] }>
  reports: { job?: string; expected_every?: string; max_runtime?: string; max_lag?: string; freshness?: string }
}

/** The joined graph of the servers and what each said. `error` is set when their graphs cannot be joined. Nodes whose datasets have checks carry `properties.check_status` (`blocked`, `fail`, `error` or `pass`), and `blocks` lists what each block stops. */
export interface LineageAnswer extends LineageGraphDoc {
  fingerprint: string
  servers: LineageServer[]
  blocks?: LineageBlock[]
  /** The newest run of each edge the servers know (plan 18 G10b): a failed one is marked on its line. */
  runs?: LineageRunDoc[]
  /** The definitions that run on the servers; two meet where they name one table. */
  definitions?: LineageDefinition[]
  error?: string
}

/** One runner's place in a channel's deployment of a definition (plan 28c E24). */
export interface DeployedInstance {
  instance: string
  host?: string
  version: number
  state: string
  reported_at: string
  error?: string
  runtime?: string
  live: boolean
  on_active: boolean
}

/** A definition in one channel: its versions, the latest change with who and when, and the runners. */
export interface DeployedChannel {
  group: string
  kind: string
  name: string
  channel: string
  active?: number
  previous?: number
  staged?: number
  last_event?: string
  last_by?: string
  last_at?: string
  history?: string
  instances: DeployedInstance[]
}

/** A definition in a channel as one runner holds it. */
export interface RunnerHolding {
  kind: string
  name: string
  channel: string
  version: number
  state: string
  reported_at: string
  error?: string
  channel_active?: number
  behind: boolean
}

export interface DeployedRunner {
  instance: string
  group: string
  host?: string
  runtime?: string
  runner_version?: string
  live: boolean
  holdings: RunnerHolding[]
}

export interface DeploymentIndex {
  definitions: { kind: string; name: string }[]
  runners: { instance: string; host?: string; live: boolean }[]
  servers: { server: string; error: string | null; nodes: number | null }[]
}

/** What the Add a server screen sends to make a join token: the server, the role ceiling, the group, how long it works and the console's address as that server reaches it. */
export interface JoinTokenRequest {
  product: string
  roles: string[]
  group: string | null
  minutes: number | null
  url: string | null
  /** For a machine's token (`host`): the services it may join, a group after a colon (`runner:eu`). */
  services?: string[]
  /** For a machine's token (`host`): the machine it joins, which the host's certificate names. */
  machine?: string
}

/** A join token just made: the command that spends it, shown once, and the token's id, scope and end. */
export interface JoinTokenMade {
  command: string
  tokenId: string
  product: string
  roles: string[]
  group: string | null
  expires: string
  /** The command names a loopback address, which only a server on the console's machine reaches. */
  loopback: boolean
  /** A machine's token, which its command asks for when it runs rather than carrying it; absent for a single server's. */
  token?: string | null
  /** The services a machine's token names. */
  services?: string[] | null
  /** The machine a machine's token joins. */
  machine?: string | null
}

/** The token for a machine's services (`dbdatakit join`): its product id, names, the services a machine's host joins and those that take a group. */
export interface JoinMachineChoice {
  id: string
  label: string
  noun: string
  services: string[]
  groupServices: string[]
}

/** A server that joins the console by a token: its id (`runner`, `proxy-x64`), the name the screen shows, the name a sentence uses, its program. */
export interface JoinProduct {
  id: string
  label: string
  noun: string
  program: string
}

/** What the Add a server form offers, as the console defines it: the servers that join, the roles a ceiling can hold, the ceiling a token gets
 * when none is chosen, and how long a token works when not told and at most (minutes). */
export interface JoinChoices {
  products: JoinProduct[]
  roles: string[]
  defaultRoles: string[]
  defaultMinutes: number
  maxMinutes: number
  machine: JoinMachineChoice
}

/** A join token still waiting to be used: never its value. */
export interface WaitingJoinToken {
  id: string
  product: string
  roles: string[]
  group: string | null
  madeBy: string
  madeAt: string
  expires: string
  tries: number
  /** The machine a machine's token joins; absent for a single server's. */
  machine?: string | null
}

/** A link of a Runner group with a Gateway group, as the console's configuration holds it (`GET /api/instances/links`). */
export interface GroupLink { runnerGroup: string; gatewayGroup: string; runnerId: string | null; runner: string | null; gatewayId: string | null; gateway: string | null; allowed: boolean; problem: string | null }

/** A Runner or Gateway group linked with no group of the other kind, with the warning Monitoring shows. */
export interface UnlinkedGroup { id: string; server: string; kind: string; group: string; warning: string }

export interface ServerLinks { links: GroupLink[]; unlinked: UnlinkedGroup[] }

export const linksKey = ['instances', 'links'] as const
export const instancesKey = ['instances'] as const
export const joinTokensKey = ['join-tokens'] as const
export const joinChoicesKey = ['join-choices'] as const
export const pendingKey = ['instances', 'pending'] as const

/** The suite's backup set as the console holds it (`GET /api/backup-set`). */
export interface BackupSetShown { directory: string | null; every_hours: number; keep: number; host_folder: string; problem: string | null }

/** The backup set a save sends (`PUT /api/backup-set`): an empty folder is none. */
export interface BackupSetChosen { directory: string | null; every_hours: number; keep: number }

export interface VaultAuditSettings { days: number; syslog: string | null; syslogCa: string | null }
export interface VaultAuditSearch { certificate: string; from: string; to: string; limit: number }
export interface VaultAuditEntry { time: string; name: string; commonName: string; role: string; serial: string; operation: string; path: string; allowed: boolean; error: string | null; remoteAddress: string }
export interface VaultAuditSearched { zone: string | null; node: string | null; entries: VaultAuditEntry[]; truncated: boolean; problem: string | null; notSearched: string[] }

export const consoleApi = {
  /** The lineage of every server that keeps one, joined by identity; `refresh` asks the servers again instead of using what was kept for half a minute. */
  lineage: (refresh = false) => request<LineageAnswer>(`/api/lineage${refresh ? '?refresh=true' : ''}`),
  deployments: {
    /** The definitions and runners the joined runners know. */
    index: (refresh = false) => request<DeploymentIndex>(`/api/lineage/deployments${refresh ? '?refresh=true' : ''}`),
    /** Where is this definition deployed? */
    where: (definition: string) => request<{ definition: string; channels: DeployedChannel[] }>(`/api/lineage/deployments?definition=${encodeURIComponent(definition)}`),
    /** What is deployed on this runner (an instance id or a host)? */
    on: (runner: string) => request<{ runner: string; instances: DeployedRunner[] }>(`/api/lineage/deployments?runner=${encodeURIComponent(runner)}`),
  },
  instances: {
    list: () => request<InstanceSummary[]>('/api/instances'),
    forget: (id: string) => request<void>(`/api/instances/${encodeURIComponent(id)}`, { method: 'DELETE' }),
    /** Forgets one instance of a server's group, at its address; the group and its other instances stay. */
    forgetInstance: (id: string, url: string) =>
      request<void>(`/api/instances/${encodeURIComponent(id)}/instances?url=${encodeURIComponent(url)}`, { method: 'DELETE' }),
    /** Hands another instance of a runner group (at its address, which must present a suite certificate of the group), or the registered one again (no address), the group's key. */
    join: (id: string, url: string | null) =>
      request<{ server: string; instance: string; already: boolean }>(`/api/instances/${encodeURIComponent(id)}/join`, { method: 'POST', body: JSON.stringify({ url }) }),
    /** Replaces the console's copy of the group's key with the key an instance of the group holds (the registered one, or the one at an address): the repair of a copy that is lost or does not open the group's state. */
    takeGroupKey: (id: string, url: string | null) =>
      request<{ server: string; instance: string; changed: boolean }>(`/api/instances/${encodeURIComponent(id)}/group-key/take`, { method: 'POST', body: JSON.stringify({ url }) }),
    /** Links a Runner group with a Gateway group: the Gateway's address goes into the Runner group's settings and the trust policy lets the Runner group call it. */
    link: (from: string, to: string) =>
      request<{ from: string; to: string; address: string; runnerAddress: string; rules: string[]; replaced: string | null }>('/api/instances/link', { method: 'POST', body: JSON.stringify({ from, to }) }),
    unlink: (from: string, to: string) =>
      request<{ from: string; to: string; rules: string[] }>('/api/instances/unlink', { method: 'POST', body: JSON.stringify({ from, to }) }),
    links: () => request<ServerLinks>('/api/instances/links'),
  },
  /** The trust policy screen: the text of `trust-policy.yaml`, saved only when it reads as a policy, then published to every trusted suite peer. */
  trustPolicy: {
    get: () => request<TrustPolicyText>('/api/trust/policy'),
    save: (yaml: string) => request<{ saved: boolean }>('/api/trust/policy', { method: 'PUT', body: JSON.stringify({ yaml }) }),
    /** The zones as the policy names them, with each OpenBao node's machine and whether it has joined. */
    zones: () => request<ZoneList>('/api/trust/zones'),
  },
  /** The console's own outbound list (`outbound.yml` of its repository): read by a viewer, stored by an administrator; the servers it manages and the identity home are added by the console. */
  outbound: {
    get: () => request<OutboundState>('/api/outbound'),
    set: (entries: string[] | null, confirm = false) => request<OutboundState>('/api/outbound', { method: 'PUT', body: JSON.stringify({ entries, confirm }) }),
    check: (entries: string[] | null) => request<{ cut_off: OutboundConnectionProblem[] }>('/api/outbound/check', { method: 'POST', body: JSON.stringify({ entries }) }),
  },
  /** The single-use tokens a server joins the console with (the Add a server screen). */
  /** The suite's backup set (`backup.yml` of the console's repository, copied to every Gateway, Runner and Workspace). Only an administrator saves it. */
  backupSet: {
    get: () => request<BackupSetShown>('/api/backup-set'),
    set: (set: BackupSetChosen) => request<BackupSetShown>('/api/backup-set', { method: 'PUT', body: JSON.stringify(set) }),
  },
  /** The audit logs of the zones' OpenBao nodes: their settings (`vault-audit.yaml` of the console's repository) and the search of the node on the console's machine. Only an administrator saves or searches. */
  vaultAudit: {
    get: () => request<VaultAuditSettings>('/api/vault-audit'),
    set: (settings: VaultAuditSettings) => request<VaultAuditSettings>('/api/vault-audit', { method: 'PUT', body: JSON.stringify(settings) }),
    search: (search: VaultAuditSearch) => request<VaultAuditSearched>('/api/vault-audit/search', { method: 'POST', body: JSON.stringify(search) }),
  },
  joinTokens: {
    choices: () => request<JoinChoices>('/api/join-tokens/choices'),
    waiting: () => request<WaitingJoinToken[]>('/api/join-tokens'),
    make: (body: JoinTokenRequest) => request<JoinTokenMade>('/api/join-tokens', { method: 'POST', body: JSON.stringify(body) }),
    cancel: (id: string) => request<void>(`/api/join-tokens/${encodeURIComponent(id)}`, { method: 'DELETE' }),
  },
}
