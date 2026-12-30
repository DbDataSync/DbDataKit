export interface Overview {
  product: string
  version: string
  instance_id: string
  started: string
  uptime_seconds: number
  /** The public listener: the addresses of `public.listen` and the group's host-name list. */
  public?: { listen: string[]; hostNames: HostNameList }
  /** The management listener: the addresses of `management.listen` (none when it is off). */
  management?: { listen: string[] }
  /** Flight SQL's listener: the addresses of `flightsql.listen`, as the running Gateway reads them. */
  flightsql: { listen: string[] }
  /** A module that is on and has a listener of its own, named like its setting (`rest` for feeds). */
  identity?: { listen: string[] }
  apps?: { listen: string[] }
  store?: { listen: string[] }
  views?: { listen: string[] }
  rest?: { listen: string[] }
  mcp?: { listen: string[] }
  data_sources: number
  users: number
  windows_accounts: number
  pass_through: boolean
  jwt: boolean
  sessions: number
  running_queries: number
  waiting_for_a_slot: number
  refused_for_want_of_a_slot_total: number
  locked_out_clients: number
  failures_last_hour: number
}

/** Who may use a data source (plan 22a GP03): `definition` when a published definition says it (the project's grants, replaced by each publish), `file` for a file made by hand. Shown, never edited, on a published one. */
export interface DataSourceGrants { groups: string[]; everyone: boolean; source: 'definition' | 'file' }
/** The serving policy of a data source and whose it is (Design: docs/serving-layer.md#publishing-a-definition-to-the-gateway): `definition` when a client publishes it (the next publish replaces `fields` whole), `file` for a file made by hand. `blocked` holds `allow_writes` and `allowed_directories`, which only an administrator sets in the data source file on the Gateway's disk. Shown, never edited. */
export interface DataSourcePolicy { origin: 'definition' | 'file'; fields: Record<string, string>; blocked: Record<string, string> }
export interface DataSourceSummary { name: string; version: string; valid: boolean; engine: string | null; access: string | null; managed_by?: string | null; grants?: DataSourceGrants | null; policy?: DataSourcePolicy | null }
/** The gateway's answer to a hand-over: `adopted` is false when the data source already was the client's. */
export interface AdoptAnswer { name: string; managed_by: string; adopted: boolean; previous_owner?: string | null }
/** One secret slot of a data source (plan 30 PB02): a secret its file names, and production's binding of it (who bound it and when); `held` says whether the Gateway holds the secret (null for an inline value). */
export interface DataSourceSecretSlot { slot: string; path: string; reference: string; channel: string; stored: boolean; held: boolean | null; bound_to: string | null; bound_by: string | null; bound_at: string | null; revision: number | null }
export interface DataSourceFile { name: string; text: string; version: string; grants?: DataSourceGrants | null; policy?: DataSourcePolicy | null; secret_slots?: DataSourceSecretSlot[] }
export interface Diagnostic { code: string; severity: string; key: string | null; file: string; line: number; column: number; message: string; fix: string | null }
export interface WriteDataSourceResult { name: string; version: string; created: boolean; diagnostics: Diagnostic[] }
export interface TestResult { ok: boolean; message?: string; kind?: string; code?: string; elapsed_ms?: number }

export interface UserRow { name: string; auth_type: string; has_password: boolean; data_sources: string[]; default_data_source: string | null; version: string }
export interface JwtMapping { claim: string; value: string; data_sources: string[]; default_data_source: string | null }
export interface Identities {
  users: UserRow[]
  windows_accounts: UserRow[]
  pass_through: boolean
  jwt: { enabled: boolean; authority: string | null; issuer: string | null; audience: string | null; name_claim: string; clock_skew_seconds: number; has_signing_key: boolean; mappings: JwtMapping[] }
  sessions: { idle_minutes: number; max_hours: number; max_failed_logins: number; lockout_minutes: number }
  auth_version: string | null
}

export interface CertificateInfo {
  mode: string
  present: boolean
  subject?: string
  issuer?: string
  self_signed?: boolean
  thumbprint?: string
  not_before?: string
  not_after?: string
  days_left?: number
  needs_renewal?: boolean
  renew_before_days: number
  names?: string[]
  fingerprint?: string
  renewable?: boolean
  names_covered?: boolean
  staged?: { fingerprint: string; not_after: string } | null
}

export interface SessionRow { id: string; user: string; method: string; data_sources: string[]; last_used: string; expires: string }
export interface QueryRow { id: string; user: string; data_source: string; kind: string; started: string; running_seconds: number; sql: string | null }
export interface LimitRow { data_source: string; max_concurrent_queries: number; max_concurrent_queries_per_user: number; acquire_timeout_seconds: number; limited: boolean; active: number; waiting: number; entered_total: number; refused_total: number }
export interface Limits { data_sources: LimitRow[]; login_throttle: { max_failed_logins: number; lockout_minutes: number; held: { client: string; user: string; failures: number; locked_until: string | null }[] } }
/** One of the failures the Gateway kept lately, in the words its client was told; `id` reads it whole. */
export interface FailureRow { id: string; at: string; where: string; kind: string | null; code: string | null; message: string }
export interface NotificationRow { id: number; kind: string; created: string; message: string }

// ---- Apps (plan 26, AP24): what the Gateway's /api/v1/apps, /app-instances, /app-navigation and /app-approvals answer ----

/** What the caller may do, as the Gateway decided it from their roles on this server; the screen only explains it (the Gateway enforces it on every call). */
export interface AppsCaller { can_publish: boolean; can_approve: boolean; you: string }
export interface AppSummary {
  name: string; version: number; versions: number[]; title: string | null; manifest_version: string | null; description: string | null
  kind: 'app' | 'portal' | null; trust: 'sandbox' | 'trusted' | null; published_by: string; published_at: string; instances: string[]
}
export interface AppAccess { model: string; entity: string; operations: string }
export interface AppEgressRow { directive: string; origins: string[] }
/** The "about" data of a version (AP18): what its manifest declares it can reach, who published it and which approval stands for these bytes. */
export interface AppAbout {
  title: string | null; description: string | null; kind: string; trust: 'sandbox' | 'trusted'; roles: string[]; models: AppAccess[]; semantic_models: string[]; egress: AppEgressRow[]
  storage: { user: boolean; instance: boolean; quota_mb: number } | null; published_by: string; published_at: string
  approval: { id: string; approved_by: string; approved_at: string; note: string | null } | null
}
export interface AppVersionRow {
  version: number; manifest_version: string | null; trust: 'sandbox' | 'trusted' | null; published_by: string; published_at: string; note: string | null
  serving: boolean; hash: string; approval_id: string | null; files: number; about: AppAbout | null
}
export interface AppDetail { name: string; serving: number | null; versions: AppVersionRow[]; caller: AppsCaller }
/** A binding as the Gateway writes it: the copy of a model's data, or with `preview` a preview binding, whose writes go to the instance's own draft. */
export type AppBindingValue = string | { copy: string; preview?: boolean }
export interface AppInstanceRow {
  name: string; app: string; title: string | null; pin: number | null; follows: boolean; instance_version: number; published_by: string; published_at: string
  /** The channel the instance runs in, and the instance it previews when it is a preview (it follows that instance's people, settings and bindings live). */
  channel: string; previews: string | null
  path: string; address: string | null; bindings: Record<string, AppBindingValue>; settings: Record<string, string>; navigation: string[]; mounted_by: string[]
  /** Where the instance, outside production, writes data that production instances use: the Gateway's sentences. */
  warnings?: string[]
  /** The host names bound to the instance, each with the address people open there; absent from a Gateway that has none. */
  host_names?: AppHostNameRow[]
  /** The version of the app the instance runs, and what the app serves now; absent when the instance's app is gone (then `problem` says so). */
  app_version?: number; serving_version?: number | null; manifest_version?: string; kind?: 'app' | 'portal'; trust?: 'sandbox' | 'trusted'
  runs_as_asked?: boolean; approval_id?: string | null; mounts?: { instance: string; path: string }[]; problem?: string
}
/** A host name bound to an instance: the name, and the address people open there (null when the Gateway serves no apps host). */
export interface AppHostNameRow { name: string; url: string | null }
export interface AppInstances {
  instances: AppInstanceRow[]; apps_address: string | null; caller: AppsCaller
  /** The Gateway's words naming the instances an earlier release kept where this one does not read them, and how to make them again; null when there are none. */
  left_in_old_place?: string | null
}
export interface NavigationSetRow { name: string; title: string; entries: { instance: string; label: string | null; icon: string | null }[] }
export interface AppApprovalRow {
  id: string; app: string; version: string; hash: string; approved_by: string; approved_at: string; note: string | null; published_version: number | null; revoked: boolean; revoked_at: string | null
  operations: AppAccess[]; egress: AppEgressRow[]
}
/** What the Gateway's `POST /api/v1/apps/check` says of files before they are published: the manifest's own diagnostics, what the version would be, and whether an approval already stands for these exact files. */
export interface AppCheckDiagnostic { code: string; severity: string; file: string; line: number; column: number; message: string; fix: string | null }
export interface AppCheck {
  ok: boolean; diagnostics: AppCheckDiagnostic[]; files: number
  name: string | null; manifest_version: string | null; trust: 'sandbox' | 'trusted' | null; hash: string | null; approval_id: string | null; next_version: number | null; about: AppAbout | null
}
export interface AppApprovals { approvals: AppApprovalRow[]; caller: AppsCaller }
export interface AppsList { apps: AppSummary[]; caller: AppsCaller }

/** A semantic model the group serves (`GET /api/v1/semantic-models`, plan 33 UE12). `served_version` is what this instance serves now; it lags the group's by a poll at most. */
export interface SemanticModelRow {
  name: string
  current_version: number | null
  versions: number
  managed_by: string | null
  served: boolean
  served_version: number | null
  failed_version: number | null
  failure: string | null
}

export interface ModelVersionRow { version: number; published_by: string | null; managed_by?: string | null; published_at: string | null }

/** One semantic model read in full (`GET /api/v1/semantic-models/{name}`): its sources and every version. */
export interface SemanticModelDetail {
  name: string
  current_version: number
  catalog: string
  sources: Record<string, string>
  ssas: string[]
  versions: ModelVersionRow[]
}

/** An entity model the group serves (`GET /api/v1/entity-models`): a DbDataStore model published to this Gateway. */
export interface EntityModelRow {
  name: string
  current_version: number
  data_source: string
  managed_by: string | null
  served_version: number | null
  failed_version: number | null
  failure: string | null
  entities: string[] | null
}

export interface EntityModelDetail { name: string; current_version: number; data_source: string; managed_by: string | null; versions: ModelVersionRow[] }

/** A secret this gateway keeps for the console (plan 33, UE16): its name and the reference a data source's file writes. Never its value. */
export interface SecretItem { name: string; reference: string }
export interface SecretsList { secrets: string[]; items: SecretItem[] }
export interface SecretWritten { name: string; reference: string; replaced: boolean }

/** server.yaml as the Gateway shows it (plan 33, UE17): secrets masked, the version of the real file, the keys a running Gateway reads at start only. */
export interface ServerSettings { text: string; version: string | null; masked: boolean; protected: string[]; restart_keys: string[] }
export interface SettingsFields { modules?: string[]; 'views.cacheSeconds'?: number; 'views.export.mode'?: string | null; 'views.export.path'?: string | null; logSql?: boolean; 'telemetry.enabled'?: boolean; 'telemetry.endpoint'?: string | null; 'telemetry.protocol'?: string; 'semantic.level'?: number; 'semantic.combine.memoryMb'?: number; 'semantic.combine.timeoutSeconds'?: number; 'semantic.combine.maxInputRows'?: number; 'rest.listen'?: string | null; 'public.basePath'?: string; 'rest.defaultLimit'?: number; 'rest.maxRows'?: number; 'identity.windows.enabled'?: boolean; 'identity.windows.kerberosAccount'?: string; 'identity.windows.ldap'?: string[]; 'identity.entra.authority'?: string; 'identity.entra.clientId'?: string; 'identity.entra.clientSecret'?: string; 'identity.entra.trustEmail'?: boolean }
export interface SettingsCheck { valid: boolean; diagnostics: Diagnostic[]; fields: SettingsFields; changed: string[]; restart_keys: string[]; problems: string[] }
export interface SettingsEdit { set?: Record<string, string | number | boolean>; remove?: string[]; list?: Record<string, string[]> }
/**
 * The export component of this Gateway (plan 32 DBR16, `GET /api/v1/views/export`): the pinned Chromium, the bundled fonts and the print page, a release asset the Install button downloads and checks. `install` is the background install:
 * idle, running (with the step and the bytes of the archive), done (`restart_needed`) or failed (the refusal in words).
 */
export interface ExportInstallProgress { state: 'idle' | 'running' | 'done' | 'failed'; step: string; bytes: number; total: number; message: string | null; restart_needed: boolean }
export interface ExportComponentState {
  platform: string | null; supported: boolean; installed: boolean; whole: boolean; directory: string; release: string | null; chromium: string | null; fonts: string | null; mode: string | null; configured: boolean
  /** Whether the component carries the browser and fonts this program was tested with (null: not installed or not whole); `pins_note` says it in words. A difference is a warning, never a refusal. */
  pins_verified: boolean | null; pins_note: string | null
  problems: string[]; summary: string; install: ExportInstallProgress
}
export interface SettingsWritten { version: string; changed: string[]; restart_keys: string[]; restart_needed: boolean; recorded: string | null }

/** What a model's catalog says (`GET /api/v1/semantic-models/{name}/catalog`, plan 14a SL12): no data source and no connection. */
export interface CatalogBinding { source: string; join: string | null; column: string; dax: string | null }
export interface CatalogAttribute { name: string; type: string; synonyms: string[]; bindings: CatalogBinding[]; sort_key: string | null; time?: boolean }
export interface CatalogDimension { name: string; label: string | null; default_role: string | null; attributes: CatalogAttribute[] }
export interface CatalogMeasure { name: string; type: string; source: string | null; aggregation: string | null; column: string | null; derived: string | null; format: Record<string, unknown> | null; synonyms: string[]; roles: Record<string, string>; filtered?: boolean }
export interface CatalogQuery { name: string; description: string | null; sql: string | null; request: Record<string, unknown> | null; parameters: Record<string, unknown> }
export interface SemanticCatalogView {
  name: string
  /** The published version this is, null for a model set up in `server.yaml`. */
  version: number | null
  published: boolean
  timezone: string
  dimensions: CatalogDimension[]
  measures: CatalogMeasure[]
  hierarchies: { name: string; levels: string[] }[]
  calendars: { name: string; date: string; implicit?: boolean; levels: Record<string, string> }[]
  segments: string[]
  queries: CatalogQuery[]
  sources: { name: string; kind: string; fact_table: string; joins: string[] }[]
}

/** What a prune answers (plan 30 PB05): the versions removed or, in a dry run, the ones that would be, the candidates kept with the reason, and the files that go with them. */
/** A slot's binding in a channel, as the shared API reads it (plan 33 SW02: who bound it and when). */
export interface DefinitionBindingRow { channel: string; slot: string; bound_to: string; revision: number; bound_by?: string | null; bound_at?: string | null }
/** A definition as the shared API describes it: what each channel serves, and the bindings. */
export interface DefinitionDescription { kind: string; name: string; latest_version: number; channels: { channel: string; active: number | null; previous: number | null; staged: number | null }[]; bindings: DefinitionBindingRow[] }
export interface PruneAnswer { kind: string; name: string; dry_run: boolean; remove: number[]; retained: { version: number; reason: string }[]; files: string[] }

/** One name of the group's host-name list: a DNS name, or a wildcard `*.apps.example.com`, with the certificate served for it (a secret reference), or none for the Gateway's. */
export interface HostNameEntry {
  name: string
  certificate?: string | null
  certificatePassword?: string | null
}

/** The group's host-name list and its marks (`GET` and `PUT /api/v1/host-names`). */
export interface HostNameList {
  names: HostNameEntry[]
  signInHost: string | null
  defaultAppHost: string | null
  /** The port people reach the Gateway at when a balancer in front listens on another; null: the listener's. */
  publicPort: number | null
}

/** One host binding: a name of the host-name list and the instance served at its root. */
export interface HostBinding { name: string; instance: string }

/** The host bindings as the Gateway answers them (`GET` and `PUT /api/v1/host-bindings`): each with why it is not served when it is not, the names of the host-name list a binding may use, whether the caller may change them, and why the file does not read when it does not. */
export interface HostBindingsAnswer {
  bindings: (HostBinding & { problem: string | null })[]
  names: string[]
  can_edit: boolean
  /** Set when `apps.home.authority` names the identity home: the client there and the callback of each served name, which that client needs among its redirect addresses. */
  sign_in?: SignInElsewhere | null
  fileProblem?: string
}

export interface SignInElsewhere {
  home: string
  client_id: string
  /** The home is not this Gateway group's own: it signs people in, and the apps get no token and no data. */
  other_group?: boolean
  callbacks: { name: string; url: string }[]
}

/** The list as the Gateway answers it: the addresses the marks give and a warning per name that does not reach this Gateway or whose certificate does not cover it. */
export interface HostNamesAnswer extends HostNameList {
  signInUrl: string | null
  appsUrl: string | null
  warnings: { name: string | null; problem: string }[]
}
