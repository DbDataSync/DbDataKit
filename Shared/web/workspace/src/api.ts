import { apiUrl, request, type OutboundState, type SchemaAssociation, type SchemaNode } from '@dbdatakit/shell'
import { PROJECT_KIND } from './projectKinds'

/** The git remote a project follows: its address (never with a login), its branch, the vault reference of its login, and the server's last fetch of it. */
export interface ProjectRemote { url: string; branch: string | null; credential: string | null; fetched_at: string | null; head: string | null; moved: boolean; failure: string | null }
/** A remote as a form sends it: the login is a vault reference, or left out for a remote that needs none. */
export interface RemoteInput { url: string; branch?: string; credential?: string }

/**
 * A project the server hosts (`GET /api/v1/workspaces`): a folder (`path`, `.` for the root) of a workspace, the git repository `workspace`, whose drafts (`drafts`, how many there are
 * now) and git remote it shares with the workspace's other projects. Its name is unique in its workspace only.
 */
export interface ProjectSummary { id: string; kind: string; title: string | null; drafts: number; created: string; remote?: ProjectRemote | null; workspace?: string; path?: string }
/**
 * A workspace the server hosts (`GET /api/v1/workspaces`): the names of the projects its `workspace.yaml` lists, how many drafts it has, its git remote, and `problem`, the sentence that says
 * why its file does not read (it then serves no project).
 */
export interface WorkspaceListing { id: string; title?: string | null; projects: string[]; drafts?: number; remote?: ProjectRemote | null; problem?: string | null }

/**
 * The key the screens hold a project by in memory: `<workspace>/<project>`, or the project's name alone when its workspace has the same name (a workspace of one project, made with
 * it). Every call of {@link workspaceApi} that takes a `project` takes this key, and each call, address and deploy names the workspace and the project apart ({@link splitProjectKey}):
 * the key is never an address or a value the server reads.
 */
export const projectKey = (project: { id: string; workspace?: string }) => (project.workspace && project.workspace !== project.id ? `${project.workspace}/${project.id}` : project.id)
/** The workspace and the project a key names. */
export const splitProjectKey = (key: string): { workspace: string; project: string } => {
  const slash = key.indexOf('/')
  return slash < 0 ? { workspace: key, project: key } : { workspace: key.slice(0, slash), project: key.slice(slash + 1) }
}

/**
 * The query keys of what belongs to a whole draft (its changes, its commits, its events), by the draft's workspace: a project's page and the draft's page across the projects read and
 * refresh the same entries, so a file saved on one is a change on the other.
 */
export const changesKey = (project: string, id: string) => ['workspace', 'changes', splitProjectKey(project).workspace, id] as const
export const historyKey = (project: string, id: string) => ['workspace', 'history', splitProjectKey(project).workspace, id] as const
export const eventsKey = (project: string, id: string) => ['workspace', 'events', splitProjectKey(project).workspace, id] as const

/** A draft: one person's branch of a workspace, shared by the workspace's projects. `mine` is whether the signed-in person owns it, and only they abandon it. */
export interface WorkspaceSummary { id: string; name: string; owner: string; mine: boolean; branch: string; base: string; created: string }

/** One thing that happened to a draft. */
export interface WorkspaceEvent { kind: string; actor: string; detail: string | null; at: string }

/** A file of a draft (`GET .../files`): its path (`/` between the parts) and its size in bytes. */
export interface WorkspaceFile { path: string; size: number }
export interface FileList { files: WorkspaceFile[]; truncated: boolean; max_file_bytes: number }

/** One file that differs from where the draft started (`GET .../changes`): both texts when `sides`, otherwise only the patch (a binary or very large file). */
export interface Change { path: string; status: string; patch: string; before: string | null; after: string | null; sides: boolean }
/** A draft's changes; `behind` counts the project's commits the draft does not have. While an update from the project waits on the person, `updating` is the commit it takes in, `conflicts` the files it left to resolve and `unresolved` those still holding conflict markers. */
export interface Changes { changes: Change[]; uncommitted: boolean; behind?: number; updating?: string | null; conflicts?: string[]; unresolved?: string[] }
/** What an update of a draft from its project did (`POST .../pull`). */
export interface Pulled { status: 'up-to-date' | 'fast-forward' | 'merged' | 'conflicts'; sha: string | null; conflicts: string[] }
export interface Commit { sha: string; message: string; author: string; when: string }
export interface Pushed { pushed: boolean; branch: string; pull_request_url: string | null }
/** What a merge did: merged inside the server, or, for a project that follows a git remote, the draft's branch pushed there with the page where its pull request is opened. */
export interface Merged { merged: boolean; sha?: string | null; fast_forward?: boolean; pushed?: boolean; branch?: string; pull_request_url?: string | null }

/** A build of a draft (`GET .../builds`): who asked, the commit it was made from, where it is and a sentence (why it failed, or what it made). */
export interface BuildSummary { id: string; draft: string; status: string; commit: string | null; requested_by: string; message: string | null; requested: string; started: string | null; finished: string | null }
/** One line the bundler said: a file and a line when it names a place (a refused import), else only the reason. */
export interface BuildDiagnostic { file?: string | null; line?: number | null; message: string; code?: string; severity?: string }
export interface BuildResult {
  status: string; message: string; app?: string | null; version?: string | null; entry?: string | null; files?: number; bundled?: string[]; notes?: string[]; diagnostics: BuildDiagnostic[]
  isolated?: boolean; isolation_setting?: string; uncommitted_changes: boolean; commit: string | null; seconds: number
  /** How the bundler ran: in a container of the sandbox launcher, or without one because none answered and `sandbox.missing` is `allow`. */
  sandbox?: 'sandboxed' | 'unsandboxed-allowed' | null
  /** The pinned Bun the build used: its path, its version and SHA-256, and the bun.pin that records it. */
  bun?: { path: string; version: string | null; sha256: string; pin: string | null } | null
  /** A kind that makes something to publish (plan 33): its name, and what it made (`package`, `tasks`, `files`; `models`, `data_sources`). */
  kind?: string; info?: Record<string, string>
}
export interface BuildDetail { build: BuildSummary; result: BuildResult | null }
/** Whether the server can build, and what it lacks (`GET /api/v1/app-build`): each problem is a sentence that says what to set. */
export interface BuildReadiness {
  ready: boolean; problems: string[]
  package_store: { folder: string; packages: number; files: number; digest: string; library: string[] } | null
  bun: { path: string; source: string; sha256?: string | null; version?: string | null } | null
  isolation: { setting: string; available: boolean }
  /** The server's sandbox for builds: `sandbox.missing`, the launcher's socket, and whether that socket is there. */
  sandbox?: { missing: string; socket: string; launcher: boolean } | null
}

/** A kind of project the server hosts (`GET /api/v1/project-kinds`) and what it publishes as, to which product (plan 33 SC20). */
/** A starting point for a new project of a kind besides its plain one (plan 27a IX21): ordinary code the author then owns. */
export interface ProjectTemplateInfo { name: string; title: string; description: string }
/**
 * A kind's files shown as forms (`files`: a glob, the schema's id, what such a file is) and the schemas they are made from, by id: what a kind added
 * by the recipe declares on the server, so the editor needs no code of its own for it (`DbDataWorkspace/README.md`, "Adding a kind of project").
 * A route with `definition` sends Gateway definitions of that kind.
 */
export interface ProjectKindInfo {
  name: string; title: string; description: string; buildable: boolean; produces?: boolean; templates?: ProjectTemplateInfo[]
  publishes: { product: string; what: string; description: string; definition?: string | null }[]
  files?: SchemaAssociation[]; schemas?: Record<string, SchemaNode>
  knowledge_files?: string | null
}
/** One finding of a kind's check of a draft: a code, a severity, and the file and line when the validator names a place. */
/** An agent project's scripted conversations, run with the model's replies written in each file (no model is called). */
export interface ConversationTurn { user: string; calls: { tool: string; arguments: string; result: string; isError: boolean }[]; answer: string; given: string[]; checks: { check: string; passed: boolean; message: string }[]; passed: boolean; problem: string | null }
export interface ConversationRun { agent: string; file: string; title: string | null; passed: boolean; problem: string | null; turns: ConversationTurn[] }
export interface ConversationRuns { ok: boolean; message: string; conversations: ConversationRun[]; diagnostics: CheckDiagnostic[] }
/** What a knowledge file of an agent project is about and which of its agents it reaches. */
export interface KnowledgeAgentReach { agent: string; reach: 'given' | 'in-play' | 'search' | 'none'; why: string }
export interface KnowledgePreview { path: string; title: string | null; role: string | null; subjects: string[]; agents: KnowledgeAgentReach[]; diagnostics: CheckDiagnostic[] }
export interface CheckDiagnostic { severity: 'error' | 'warning' | 'info'; code: string; message: string; file: string | null; line: number | null }
export interface CheckResult { kind: string; ok: boolean; diagnostics: CheckDiagnostic[] }
/** One test of a test run. */
export interface TestLine {
  file: string; passed: boolean; message: string | null; milliseconds: number
  /** A Build test's name, status, violating-row count and first violating rows; an integration's test has none of them. */
  name?: string | null; status?: 'pass' | 'fail' | 'warn' | 'error' | null; violations?: number | null; columns?: string[] | null; rows?: (string | null)[][] | null
}
/** How a draft's tests ran: an integration's in the sandbox, without it (allowed) or refused for want of it; a Build project's in the Workspace on a DuckDB with no database; `not-run` when nothing ran. */
export type TestIsolation = 'sandboxed' | 'unsandboxed-allowed' | 'refused' | 'workspace' | 'not-run'
/** Build's support matrix for the engines of a draft's connections (`matrix show`): a cell per target in each row. */
export interface SupportMatrix {
  version: string; targets: string[]; constructs: { construct: string; cells: { status: string; note: string | null }[] }[]; others: { name: string; engine: string }[]
}

/** A column a query returns with the logical type a model declares for it (`model columns`): null when its type has none, with why. */
export interface BuildColumnType { name: string; type: string | null; nullable: boolean; reason: string }

/** A draft's tests run (`test run`): an integration's or a Build project's. */
export interface TestRun { ok: boolean; message: string; isolation: TestIsolation; tests: TestLine[]; diagnostics: CheckDiagnostic[] }
/** What a Gateway or a Runner answered a publish with: an app's version, a package's version on a channel, or the models published. */
export interface PublishedAnswer {
  app?: string; version?: number; hash?: string; target?: string; gateway?: string
  /** a preview with data: the preview instance, the instance it previews and where the Gateway serves it */
  instance?: string; previews?: string; preview_path?: string | null; preview_address?: string | null
  package?: string; channel?: string; mode?: string; changed?: boolean; uploaded?: number; skipped?: number; tasks?: string[]; runner?: string
  models?: { model: string; data_source?: string; data_sources?: Record<string, string>; version?: number | null; created?: boolean | null; unchanged?: boolean | null; adopted?: string | string[] | null }[]
}
/** The Runner's test of a slot's binding, asked through the console for what a deploy published (`POST /api/deploys/{id}/binding-test`): how far the bound login got and where it was tried; never a value. */
export interface BindingTestAnswer { slot: string; ok: boolean; step: string; message: string; connected: boolean; package: string; channel: string; target: string; instance?: string }
/** A task started on a Runner for the signed-in person (`POST /api/deploys/{id}/runs`). */
export interface StagedRunStarted { run_id: string; task: string; package: string; channel: string; version: string; target: string; runner: string; instance?: string; on_behalf_of: string; warning?: string | null }
/** A run read back from the Runner through the console (`GET /api/deploys/{id}/runs/{run}`): its outcome, its failure and, with `step`, the steps of that name it recorded (their results). */
export interface StagedRun { id: string; task: string; outcome: string; started: string; finished: string | null; version: string | null; failure: { kind: string | null; message: string } | null; steps?: { key: string; started: string; completed: string | null; result: unknown }[] }
/** What a publish says besides the target and the note: for a Runner the channel (and whether it serves at once, the slots to bind), for a Gateway the data source of the models and, once the person confirmed it (plan 33 SC21f), the data sources made by hand the models may go on (`adopt`). */
export interface PublishOptions { channel?: string; serve?: boolean; bind?: Record<string, string>; data_source?: string; adopt?: string[]; model?: string }
/** The Gateway refused a publish for want of an adoption (SC21f): the data source a model would go on and who made it (`hand`: by hand or by an administrator). A screen asks the person, then publishes again with `adopt`. */
export interface AdoptionRequest { data_source: string; made_by: string }

/** One file a compile of a draft makes, against the draft's committed `rendered/`: its text comes with an added or changed one (`truncated` when it was too large to send). */
export interface CompiledFile { path: string; status: 'added' | 'changed' | 'unchanged' | 'removed'; content: string | null; truncated: boolean }
export interface CompileResult { ok: boolean; message: string | null; diagnostics: CheckDiagnostic[]; files: CompiledFile[] }
/** What one model is lowered and rendered to: a file per connection, with its text. */
export interface LoweredResult { ok: boolean; diagnostics: CheckDiagnostic[]; files: { path: string; content: string }[] }
/** One table of a run on generated rows: columns, the rows kept (`row_count` is complete), or the error that stopped it. */
export interface SampleTable { name: string; kind: string; origin: string | null; columns: { name: string; type: string }[]; row_count: number; rows: (string | null)[][]; error: string | null; warnings: string[] }
export interface SampleResult { ok: boolean; diagnostics: CheckDiagnostic[]; data: { tables: SampleTable[] } | null }
/** One case of a script's test: what went in, what came out, and why when that is not obvious. */
export interface ScriptCase { input: string; output: string | null; note: string | null }
/**
 * A script tested in the Workspace's sandbox against generated input (`script test`): `ok` is false when the script did not compile, threw or does not exist; `error` has the compiler's or the script's words and
 * `message` the test's sentence; `isolation` says how it ran.
 */
export interface ScriptTest { ok: boolean; message: string; isolation: TestIsolation; name: string; kind: string; source: string; cases: ScriptCase[]; log: string[]; error: string | null }
/** One script of `config/scripts/`; `error` is why its manifest cannot be read. */
export interface ScriptEntry { name: string; kind: string; language: string; error: string | null }
/** The answer of a Sync draft's tool route: `ok` is false when the program did not answer (the findings say why), `data` is its document. */
export interface ToolAnswer<T> { ok: boolean; diagnostics: CheckDiagnostic[]; data: T | null }
/** A package of a Sync library: its NuGet id and the exact version installed. */
export interface SyncPackage { id: string; version: string }
/** A library of a Sync draft (`libraries/<id>/library.csx`): its packages, the factory type, whether its store (`lib/`, ignored by git) is restored on the server, and why its file could not be read. */
export interface SyncLibrary { id: string; factory_type: string; packages: SyncPackage[]; restored: boolean; problem: string | null }
/** A driver of a Sync draft (`drivers/<id>/`): a descriptor (`driver.yaml`) or a compiled one (`driver.csx`), the library it uses, and why it could not be read. */
export interface SyncDriver { id: string; kind: string; display_name: string | null; library: string | null; packages: SyncPackage[]; problem: string | null }
/** A ready-made driver a descriptor driver can start from, with the library it binds. */
export interface SyncDriverTemplate { id: string; display_name: string; description: string; library: string | null }
/** What installing a library or a driver asks: see `installLibrary` and `installDriver`. */
export interface SyncLibraryInstall { packages: string[]; version: string; id?: string; factory_type?: string }
export interface SyncDriverInstall { id: string; version: string; library?: string; template?: string; display_name?: string; factory_type?: string; package?: string; driver_type?: string }
/** What the set's task `library-validate` answered on a Runner: whether the connection's driver staged and wrote through the library, with which provider and writer, and why not. */
export interface LibraryValidation { library: string; connection: string; ok: boolean; stagingProvider: string | null; writer: string | null; rowsWritten: number; message: string | null }
/** One statement of a provisioning plan: what it does, the exact text a server would run, why, and where it runs (`database` or `table`). */
/** A step of a provisioning plan in the suite's structure-step shape: what it changes, what it does, the statement, how risky it is and why, and whether it runs on the database or the table. */
export interface ProvisioningStep { object: string; description: string; text: string; risk: 'safe' | 'risky' | 'destructive'; reasons: string[]; scope: string }
/** One side's plan: `state` is `satisfied` (nothing to do), `missing` (the steps change it), `unsupported` (the warnings say why) or `unknown` (a cache cannot say; the warnings say why). */
export interface ProvisioningSide { action: string; state: 'satisfied' | 'missing' | 'unsupported' | 'unknown'; steps: ProvisioningStep[]; warnings: string[] }
export interface ProvisioningEndpoint { connection: string; table: string }
export interface ProvisioningMapping { mapping: string; source: ProvisioningEndpoint | null; target: ProvisioningEndpoint | null; source_plan: ProvisioningSide | null; target_plan: ProvisioningSide | null; excluded: string | null }
/** The plan of each mapping of a replication, made from the draft's catalog cache (no connection was opened). */
export interface ProvisioningPlan { replication: string; cache_generated_at: string | null; cache_server: string | null; mappings: ProvisioningMapping[] }
/** One entity's sample rows: its table (`model.entity`), the file that made them (null: the generator), how many there are and the first of them as text. */
export interface EntitySample { table: string; file: string | null; count: number; columns: { name: string; type: string; nullable: boolean }[]; rows: (string | null)[][] }
/** What a store project's Sample answered: every entity's rows, or why the run stopped (naming its file). */
export interface StoreSampleResult { ok: boolean; error: string | null; seed: number; scale: number; entities: EntitySample[] }
/** A replication's source table as its sample filled it: the connection it is read on and the mappings that read it, then the rows as an entity's. */
export interface SyncSampleTable extends EntitySample { connection: string; mappings: string[] }
/** A replication's target table after it ran on the sample rows: the mappings that write it, its rows, what of the mappings the run left out and why a pass failed. */
export interface SyncSampleTarget { table: string; connection: string; mappings: string[]; count: number; columns: EntitySample['columns']; rows: EntitySample['rows']; notes: string[]; errors: string[] }
/** What a sync project's Sample answered for one replication: each source table's rows, the target tables after the replication ran on them, the mappings with no table to fill, why the replication did not run, or why the sample stopped (naming its file). */
export interface SyncSampleResult { ok: boolean; error: string | null; seed: number; scale: number; replication: string; skipped: string[]; tables: SyncSampleTable[]; targets: SyncSampleTarget[]; runError: string | null }
/** A column of a table a seed fills, as the model declares it (the type DuckDB runs the seed in). */
export interface SeedColumn { name: string; type: string; nullable: boolean }
/** A table of a draft's model a seed can fill: its columns and key, the connections a build project loads it on, and the file of its seed (null: none yet). */
export interface SeedTableInfo { table: string; columns: SeedColumn[]; key: string[]; connections: string[]; seed: string | null }
/** A table's delete guard: set by `seeds/delete-guards.yaml` or the default (at most half of the rows deleted by one load); `none` checks nothing. */
export interface SeedGuard { set: boolean; mode: 'none' | 'ratio'; max_ratio: number | null }
/** One seed as it ran: its table and file, its row count, its columns and key, where it is loaded, its guard and its first rows as text. */
export interface SeedPreview { table: string; file: string; count: number; columns: SeedColumn[]; key: string[]; connections: string[]; guard: SeedGuard; rows: (string | null)[][] }
/** What the Workspace answered of a draft's seeds: the tables a seed can fill, the seeds that ran, and what a deploy would refuse (each naming its file). */
export interface SeedsResult { kind: string; ok: boolean; errors: string[]; warnings: string[]; tables: SeedTableInfo[]; seeds: SeedPreview[] }
export interface SampleOptions { models?: string[]; rows?: number; seed?: number; limit?: number }

const enc = encodeURIComponent
/** A file's path as it goes in an address: each part escaped, the `/` between them kept. */
export const filePath = (path: string) => path.split('/').map(enc).join('/')
const workspacePath = (key: string) => `/api/v1/workspaces/${enc(splitProjectKey(key).workspace)}`
/** A draft's address: what belongs to the whole workspace (files by their repository path, changes, history, commit, push, pull, merge, events). */
const draft = (key: string, id: string) => `${workspacePath(key)}/drafts/${enc(id)}`
/** A project of a draft: the kind's calls, builds and previews, and files by their path inside the project's folder. */
const ws = (key: string, id: string) => `${draft(key, id)}/projects/${enc(splitProjectKey(key).project)}`
const builds = (project: string, id: string) => `${ws(project, id)}/builds`
const json = (body: unknown): RequestInit => ({ method: 'POST', body: JSON.stringify(body), headers: { 'Content-Type': 'application/json' } })

/** The Workspace server's calls through the console's relay, as the signed-in person; the server checks the role on every call. */
export const workspaceApi = {
  /** The server's outbound list (`GET /api/v1/outbound`), kept in its state, and the destinations it added itself. */
  outbound: () => request<OutboundState>('/api/v1/outbound'),
  /** Stores the list (an administrator's); `null` removes it. */
  setOutbound: (entries: string[] | null, confirm = false) => request<OutboundState>('/api/v1/outbound', { method: 'PUT', body: JSON.stringify({ entries, confirm }) }),
  projects: () => request<{ projects: ProjectSummary[] }>('/api/v1/workspaces').then((r) => r.projects),
  /** The workspaces hosted, each with its projects, and the projects themselves: one read of `GET /api/v1/workspaces`. */
  hosted: () => request<{ projects: ProjectSummary[]; workspaces: WorkspaceListing[] }>('/api/v1/workspaces'),
  /** Takes a project out of its workspace (an administrator's): its line in `workspace.yaml` and its folder, in one commit on the workspace's branch. */
  removeProject: (workspace: string, project: string) => request<void>(`/api/v1/workspaces/${enc(workspace)}/projects/${enc(project)}`, { method: 'DELETE' }),
  /**
   * Makes a project: in `workspace` (made when the server does not host it yet, at `path`), or, with no workspace, a new workspace of that name holding it at its root; with a `remote`,
   * a workspace cloned from that git remote.
   */
  createProject: (id: string, title: string | null, kind?: string, template?: string, remote?: RemoteInput, workspace?: string, path?: string) =>
    request<ProjectSummary>(workspace ? `/api/v1/workspaces/${enc(workspace)}/projects` : '/api/v1/workspaces',
      json({ id, ...(title ? { title } : {}), ...(kind && kind !== PROJECT_KIND.app ? { kind } : {}), ...(template ? { template } : {}), ...(remote ? { remote } : {}), ...(path ? { path } : {}) })),
  /** Gives a project's workspace a git remote, changes it, or takes it away (null). */
  setRemote: (project: string, remote: RemoteInput | null) => request<{ id: string; remote: ProjectRemote | null; outcome: 'pushed' | 'updated' | 'same' | null }>(`${workspacePath(project)}/remote`, { method: 'PUT', body: JSON.stringify({ remote }) }),
  /** Fetches the remote of a project's workspace (a fetch in the last half minute is answered from the server's memory). */
  fetchRemote: (project: string) => request<{ id: string; remote: ProjectRemote | null }>(`${workspacePath(project)}/fetch`, { method: 'POST' }).then((r) => r.remote),
  projectKinds: () => request<{ kinds: ProjectKindInfo[] }>('/api/v1/project-kinds').then((r) => r.kinds),
  check: (project: string, id: string) => request<CheckResult>(`${ws(project, id)}/check`),
  runTests: (project: string, id: string) => request<TestRun>(`${ws(project, id)}/tests`, { method: 'POST' }),
  modelColumns: (project: string, id: string, connection: string, columns: { name: string; type: string; nullable: boolean }[]) =>
    request<{ columns: BuildColumnType[] }>(`${ws(project, id)}/model-columns`, json({ connection, columns })),
  matrix: (project: string, id: string) => request<SupportMatrix>(`${ws(project, id)}/matrix`),
  /** Compiles a Sync draft's script and runs it against `rows` rows of generated input in the Workspace's sandbox; the draft does not change. */
  testScript: (project: string, id: string, name: string, rows: number) => request<ScriptTest>(`${ws(project, id)}/scripts/${encodeURIComponent(name)}/test`, json({ rows })),
  /** Compiles the draft on a copy, offline (plan 33 SC20l): what `project compile` would write into `rendered/`, shown against what is committed; nothing in the draft changes. */
  compile: (project: string, id: string) => request<CompileResult>(`${ws(project, id)}/compile`, json({})),
  /** The text one model file is lowered and rendered to, read only. */
  lowered: (project: string, id: string, path: string) => request<LoweredResult>(`${ws(project, id)}/lowered`, json({ path })),
  /** Models run on generated rows, offline: the same seed gives the same rows. */
  sample: (project: string, id: string, options: SampleOptions = {}) => request<SampleResult>(`${ws(project, id)}/sample`, json(options)),
  /** A store project's sample rows per entity (its `samples/` queries and table files, the generator for the rest), offline, the draft untouched: the same seed gives the same rows. */
  storeSample: (project: string, id: string, options: { seed?: number; scale?: number; limit?: number } = {}) => request<StoreSampleResult>(`${ws(project, id)}/store-sample`, json(options)),
  syncSample: (project: string, id: string, options: { replication: string; seed?: number; scale?: number; limit?: number }) => request<SyncSampleResult>(`${ws(project, id)}/sync-sample`, json(options)),
  /** A build or store draft's seeds run as a deploy would run them, offline: each seed's first `limit` rows, its guard, and what a deploy would refuse; the draft untouched and no target opened. */
  seeds: (project: string, id: string, limit = 50) => request<SeedsResult>(`${ws(project, id)}/seeds`, json({ limit })),
  /** The scripts of a Sync draft with the slot each fills (read with Sync's own reader on the server). */
  scripts: (project: string, id: string) => request<ToolAnswer<{ scripts: ScriptEntry[] }>>(`${ws(project, id)}/scripts`),
  /** Runs the scripted conversations of an agent draft's saved files. */
  testConversations: (project: string, id: string) => request<ConversationRuns>(`${ws(project, id)}/conversations/test`, json({})),
  /** What a knowledge file, as typed, is about and which agents of the agent draft it reaches. */
  previewKnowledge: (project: string, id: string, path: string, content: string) => request<KnowledgePreview>(`${ws(project, id)}/knowledge/preview`, json({ path, content })),
  /** The libraries of a Sync draft, read with Sync's own code on the server; nothing is loaded. */
  syncLibraries: (project: string, id: string) => request<ToolAnswer<{ libraries: SyncLibrary[] }>>(`${ws(project, id)}/sync/libraries`),
  /** Installs a library into the draft (a catalog id such as `mysql-connector` stands for its package): `library.csx` and `library.lock` are written, the store is restored on the server. */
  installSyncLibrary: (project: string, id: string, body: SyncLibraryInstall) => request<ToolAnswer<{ library: string }>>(`${ws(project, id)}/sync/libraries/install`, json(body)),
  /** Restores the store of one library, or of every library when `library` is not given, from its lock. */
  restoreSyncLibraries: (project: string, id: string, library?: string) => request<ToolAnswer<{ restored: unknown }>>(`${ws(project, id)}/sync/libraries/sync`, json(library ? { id: library } : {})),
  /** Removes a library's folder from the draft. */
  uninstallSyncLibrary: (project: string, id: string, library: string) => request<ToolAnswer<{ uninstalled: string }>>(`${ws(project, id)}/sync/libraries/uninstall`, json({ id: library })),
  /** The drivers of a Sync draft and the ready-made templates a descriptor driver can start from. */
  syncDrivers: (project: string, id: string) => request<ToolAnswer<{ drivers: SyncDriver[]; templates: SyncDriverTemplate[] }>>(`${ws(project, id)}/sync/drivers`),
  /** Installs a driver into the draft: a descriptor driver (from a template or the minimal one, with its library) or, with `package` and `driver_type`, a compiled one. */
  installSyncDriver: (project: string, id: string, body: SyncDriverInstall) => request<ToolAnswer<{ driver: string; file: string; library: string | null }>>(`${ws(project, id)}/sync/drivers/install`, json(body)),
  /** Removes a driver's folder from the draft. */
  uninstallSyncDriver: (project: string, id: string, driver: string) => request<ToolAnswer<{ uninstalled: string }>>(`${ws(project, id)}/sync/drivers/uninstall`, json({ id: driver })),
  /** The column lineage of a Build draft as `project show graph --columns` computes it, read only (plan 33 SC20h); with `column` (`model.column`) also what that column comes from and what is built from it. `data` is the tool's own document. */
  lineage: (project: string, id: string, column?: string) => request<ToolAnswer<unknown>>(`${ws(project, id)}/lineage`, json(column ? { column } : {})),
  /** The mapped models `project import --from-cache` would make of the draft's catalog cache for one connection (plan 33 SC20k): on a copy, nothing written; `data` is the tool's own document with the text of each file it wrote. With no `tables` it refreshes the descriptors the project has. */
  importPreview: (project: string, id: string, connection: string, tables: string[] = []) => request<ToolAnswer<unknown>>(`${ws(project, id)}/import-preview`, json({ connection, ...(tables.length > 0 ? { tables } : {}) })),
  /**
   * The provisioning plan of one replication of a Sync draft, offline, from the draft's `catalog-cache.yaml`. With `unsaved` (a path of `config/`,
   * `drivers/<folder>/driver.yaml` or `catalog-cache.yaml` and its text) the plan reads the draft as the person sees it. Applying is the set's task `provision` on a Runner.
   */
  provisioningPlan: (project: string, id: string, replication: string, unsaved: Record<string, string | null> = {}, signal?: AbortSignal, facts: Record<string, { database: string | null; settings: Record<string, string> }> = {}) =>
    request<ToolAnswer<ProvisioningPlan>>(`${ws(project, id)}/provisioning-plan`, { ...json({ replication, ...(Object.keys(unsaved).length > 0 ? { unsaved } : {}), ...(Object.keys(facts).length > 0 ? { facts } : {}) }), signal }),
  /** The commits in which one file changed (newest first), and its text as one of them committed it (plan 33 SC21e). */
  fileHistory: (project: string, id: string, path: string) => request<{ path: string; commits: Commit[] }>(`${ws(project, id)}/file-history/${filePath(path)}`).then((r) => r.commits),
  fileAt: (project: string, id: string, sha: string, path: string) => request<{ path: string; sha: string; content: string }>(`${ws(project, id)}/file-at/${enc(sha)}/${filePath(path)}`).then((r) => r.content),
  /** The drafts of a project's workspace. */
  workspaces: (project: string) => request<{ drafts: WorkspaceSummary[] }>(`${workspacePath(project)}/drafts`).then((r) => r.drafts),
  createWorkspace: (project: string, name: string) => request<WorkspaceSummary>(`${workspacePath(project)}/drafts`, json({ name })),
  abandon: (project: string, id: string) => request<void>(draft(project, id), { method: 'DELETE' }),
  files: (project: string, id: string) => request<FileList>(`${ws(project, id)}/files`),
  /** The files of the whole draft, by their path in the repository (every project's, and `workspace.yaml`). */
  draftFiles: (project: string, id: string) => request<FileList>(`${draft(project, id)}/files`),
  /** A file of the whole draft by its path in the repository. */
  readDraftFile: (project: string, id: string, path: string) => request<{ path: string; content: string }>(`${draft(project, id)}/files/${filePath(path)}`).then((r) => r.content),
  readFile: (project: string, id: string, path: string) => request<{ path: string; content: string }>(`${ws(project, id)}/files/${filePath(path)}`).then((r) => r.content),
  writeFile: (project: string, id: string, path: string, content: string) => request<{ path: string; created: boolean; size: number }>(`${ws(project, id)}/files/${filePath(path)}`, { method: 'PUT', body: JSON.stringify({ content }) }),
  deleteFile: (project: string, id: string, path: string) => request<void>(`${ws(project, id)}/files/${filePath(path)}`, { method: 'DELETE' }),
  moveFile: (project: string, id: string, from: string, to: string) => request<{ from: string; to: string }>(`${ws(project, id)}/move`, json({ from, to })),
  changes: (project: string, id: string) => request<Changes>(`${draft(project, id)}/changes`),
  history: (project: string, id: string) => request<{ commits: Commit[] }>(`${draft(project, id)}/history`).then((r) => r.commits),
  commit: (project: string, id: string, message: string) => request<{ committed: boolean; sha: string | null }>(`${draft(project, id)}/commit`, json({ message })),
  push: (project: string, id: string) => request<Pushed>(`${draft(project, id)}/push`, { method: 'POST' }),
  merge: (project: string, id: string) => request<Merged>(`${draft(project, id)}/merge`, { method: 'POST' }),
  /** Updates the draft from its project (from the remote first, for a project that follows one). */
  pull: (project: string, id: string) => request<Pulled>(`${draft(project, id)}/pull`, { method: 'POST' }),
  /** Puts the draft back as it was before an update that left files to resolve. */
  abortPull: (project: string, id: string) => request<{ aborted: boolean }>(`${draft(project, id)}/pull/abort`, { method: 'POST' }),
  readiness: () => request<BuildReadiness>('/api/v1/app-build'),
  builds: (project: string, id: string) => request<{ builds: BuildSummary[] }>(builds(project, id)).then((r) => r.builds),
  build: (project: string, id: string, build: string) => request<BuildDetail>(`${builds(project, id)}/${enc(build)}`),
  requestBuild: (project: string, id: string) => request<BuildSummary>(builds(project, id), { method: 'POST' }),
  /** Where a build's preview is served from (through the relay): a page for a frame, with no network and no data. */
  previewUrl: (project: string, id: string, build: string) => apiUrl(`${builds(project, id)}/${enc(build)}/preview/`),
  events: (project: string, id: string) => request<{ events: WorkspaceEvent[] }>(`${draft(project, id)}/events`).then((r) => r.events),
}
