import { request } from '@dbdatakit/shell'

/** A problem found in a file, with where it is (plan 27a: `agent check`, the strict readers). */
export interface Diagnostic { code: string; severity: string; file: string; line: number; column: number; message: string; fix: string | null }

/** The three prompting settings, as the server writes them. */
export type Prompting = 'Ask' | 'AskOnce' | 'DoNotAsk'

export interface AgentListing { name: string; title: string | null; description: string | null; audience: string; modelSlot: string; problems: number; modelBound: boolean }

/** What one tool will ask, and the layer that sets it (AG30). `warning` is set when the agent's own setting has no effect. */
export interface ToolPrompting {
  tool: string; source: string; traits: string[]; own: Prompting; ownFrom: string; policyForTool: Prompting | null; policyMinimum: Prompting | null; policyMinimumTrait: string | null
  agent: Prompting | null; effective: Prompting; layer: string; warning: string | null
}

export interface SpaceGroup { name: string; tokens: number; share: number }
export interface SpacePart { name: string; tokens: number }

/** The model's space for an agent: what is always given against the budget (AG31). */
export interface ModelSpace {
  agent: string; window: number; budgetTokens: number; totalTokens: number; over: boolean; usedShareOfBudget: number; basis: string; groups: SpaceGroup[]; parts: SpacePart[]; refusal: string | null
}

export interface SkillView { name: string; description: string; version: string; file: string; bodyTokens: number; descriptionTokens: number; fits: boolean; refusal: string | null; exportFiles: Record<string, string> }

export interface AgentDetail {
  name: string; file: string; yaml: string; diagnostics: Diagnostic[]; prompting: ToolPrompting[]; space: ModelSpace | null; skills: SkillView[]; instructions: string[]; tools: string[]; modelBound: boolean
}

export interface PolicyChange { setting: string; loosens: boolean; text: string }
export interface PolicyPreview { diagnostics: Diagnostic[]; changes: PolicyChange[]; loosens: boolean }

export interface Conversation {
  id: string; agent: string; agentVersion: string; person: string; personName: string; origin: string; channel: string | null; workspace: string | null; title: string | null; status: string; stopReason: string | null; startedAt: string; updatedAt: string
}
export interface TurnText { conversationId: string; seq: number; role: string; content: string; createdAt: string }
export interface TurnRecord { id: string; conversationId: string; turn: number; person: string; agent: string; agentVersion: string; model: string | null; inputTokens: number; outputTokens: number; cost: number; contextPrint: string | null; contextRecord: string | null; recordedAt: string }
export interface AuditRow { id: string; conversationId: string | null; turn: number | null; kind: string; person: string; personName?: string; agent: string; agentVersion: string; origin: string; tool: string | null; arguments: string | null; detail: string | null; occurredAt: string }
export interface Approval { id: string; conversationId: string | null; person: string; personName?: string; answeredByName?: string; agent: string; agentVersion: string; origin: string; tool: string; preview: string; arguments: string | null; traits: string; status: string; requestedAt: string; answeredAt: string | null; answeredBy: string | null; note: string | null }
export interface ConversationView { conversation: Conversation; text: TurnText[]; turns: TurnRecord[]; audit: AuditRow[]; approvals: Approval[]; running: boolean }
export interface UsageRow { key: string; personName?: string; turns: number; inputTokens: number; outputTokens: number; cost: number }
export interface AgentToken { id: string; name: string; createdAt: string; expiresAt: string | null; revokedAt: string | null; lastUsedAt: string | null; active: boolean }
export interface ClientRule { setting: string; match: string; channel: string | null; item: string; where: string }
export interface ClientToken { id: string; createdAt: string; expiresAt: string | null; revokedAt: string | null; lastUsedAt: string | null; active: boolean }
export interface McpClient { id: string; name: string; description: string | null; connection: string; owner: string; ownerName: string; createdAt: string; rules: ClientRule[]; tokens: ClientToken[] }
export interface ExternalConnection { name: string; locality: string }
export interface MadeToken { token: string; user: string; client?: string; record: { id: string; name: string; createdAt: string; expiresAt: string | null } }
export interface ModelEntryView { id: string; window: number; maxOutput: number; priceInput: number | null; priceOutput: number | null }
export interface ProviderView {
  name: string; file: string; yaml: string; kind: string | null; endpoint: string | null; cloud: boolean | null; purpose: string | null; keyReference: string | null
  keyAvailable: boolean; keyProblem: string | null; models: ModelEntryView[]; diagnostics: Diagnostic[]
}
export interface ModelsView {
  providers: ProviderView[]; agentSlots: { slot: string; agents: string[]; bound: boolean }[]; secretPrefix: string
}
export interface ProviderTest { ok: boolean; message: string; answer: string | null; inputTokens: number | null; outputTokens: number | null; milliseconds: number; temporary: boolean; dimensions?: number | null }

export interface MemoryItem { id: string; kind: 'person' | 'work'; agent: string | null; text: string; createdAt: string; updatedAt: string }

export interface Usage { byPerson: UsageRow[]; byAgent: UsageRow[]; install: UsageRow | null }

/** Where a Build agent works (plan 27a AG14): a Build server, one of its projects and, for anything that changes files, the person's own workspace. */
export interface BuildTarget { server: string; project: string; workspace?: string }
export interface BuildTargets { servers: { id: string; name: string }[]; projects: { id: string }[] | null; workspaces: { id: string; name?: string; owned?: boolean }[] | null }

/** The target a conversation starts on, or nothing when no server and project are chosen (an agent of the console's own commands needs none). */
export function buildTarget(server: string, project: string, workspace: string): BuildTarget | undefined {
  return server && project ? { server, project, ...(workspace ? { workspace } : {}) } : undefined
}

/** What the target says in a line: which server and project, and whether files can be changed. */
export const targetLine = (t: BuildTarget | undefined): string =>
  t ? `${t.server} / ${t.project}${t.workspace ? ` / workspace ${t.workspace}` : ' (read only: no workspace)'}` : 'the console'

const targetQuery = (server?: string, project?: string): string => {
  const q = new URLSearchParams()
  if (server) q.set('server', server)
  if (server && project) q.set('project', project)
  return q.size > 0 ? `?${q.toString()}` : ''
}

const json = (method: string, body?: unknown): RequestInit => ({ method, body: body === undefined ? undefined : JSON.stringify(body) })

export const agentsApi = {
  definitions: () => request<AgentListing[]>('/api/agents/definitions'),
  definition: (name: string) => request<AgentDetail>(`/api/agents/definitions/${encodeURIComponent(name)}`),
  check: (name: string, yaml: string) => request<AgentDetail>(`/api/agents/definitions/${encodeURIComponent(name)}/check`, json('POST', { yaml })),
  save: (name: string, yaml: string) => request<AgentDetail>(`/api/agents/definitions/${encodeURIComponent(name)}`, json('PUT', { yaml })),
  policy: () => request<{ yaml: string; diagnostics: Diagnostic[] }>('/api/agents/policy'),
  previewPolicy: (yaml: string) => request<PolicyPreview>('/api/agents/policy/preview', json('POST', { yaml })),
  savePolicy: (yaml: string, confirmed: boolean) => request<{ saved: boolean; changes: PolicyChange[] }>('/api/agents/policy', json('PUT', { yaml, confirmed })),
  conversations: (all: boolean) => request<Conversation[]>(`/api/agents/conversations?all=${all}`),
  start: (agent: string, title?: string, target?: BuildTarget) => request<Conversation>('/api/agents/conversations', json('POST', { agent, title, ...target })),
  buildTargets: (server?: string, project?: string) => request<BuildTargets>(`/api/agents/build-targets${targetQuery(server, project)}`),
  installBuildHelper: (server: string, project: string) => request<AgentDetail>('/api/agents/build-helper/install', json('POST', { server, project })),
  conversation: (id: string) => request<ConversationView>(`/api/agents/conversations/${encodeURIComponent(id)}`),
  send: (id: string, text: string) => request<void>(`/api/agents/conversations/${encodeURIComponent(id)}/messages`, json('POST', { text })),
  cancel: (id: string) => request<void>(`/api/agents/conversations/${encodeURIComponent(id)}/cancel`, json('POST')),
  approvals: (pending: boolean, all: boolean) => request<Approval[]>(`/api/agents/approvals?pending=${pending}&all=${all}`),
  answer: (id: string, approve: boolean, note?: string) => request<Approval>(`/api/agents/approvals/${id}`, json('POST', { approve, note })),
  audit: (filter: { person?: string; agent?: string; origin?: string; kind?: string }) => {
    const query = new URLSearchParams(Object.entries(filter).filter(([, v]) => v) as [string, string][]).toString()
    return request<AuditRow[]>(`/api/agents/audit${query ? `?${query}` : ''}`)
  },
  usage: () => request<Usage>('/api/agents/usage'),
  models: () => request<ModelsView>('/api/agents/models'),
  testProvider: (name: string, model: string) => request<ProviderTest>(`/api/agents/models/providers/${encodeURIComponent(name)}/test`, json('POST', { model })),
  memories: (work?: string) => request<MemoryItem[]>(`/api/agents/memories${work ? `?work=${encodeURIComponent(work)}` : ''}`),
  editMemory: (id: string, text: string, work?: string) => request<{ message: string }>(`/api/agents/memories/${encodeURIComponent(id)}`, json('PUT', { text, work })),
  forgetMemory: (id: string, work?: string) => request<{ message: string }>(`/api/agents/memories/${encodeURIComponent(id)}${work ? `?work=${encodeURIComponent(work)}` : ''}`, json('DELETE')),
  tokens: () => request<AgentToken[]>('/api/agents/tokens'),
  makeToken: (name: string, connection: string, days?: number) => request<MadeToken>('/api/agents/tokens', json('POST', { name, connection, days })),
  clients: (all: boolean) => request<McpClient[]>(`/api/agents/clients?all=${all}`),
  clientConnections: () => request<ExternalConnection[]>('/api/agents/clients/connections'),
  registerClient: (name: string, connection: string, description?: string) => request<McpClient>('/api/agents/clients', json('POST', { name, connection, description })),
  removeClient: (id: string) => request<void>(`/api/agents/clients/${encodeURIComponent(id)}`, json('DELETE')),
  issueClientToken: (id: string, days?: number) => request<MadeToken>(`/api/agents/clients/${encodeURIComponent(id)}/tokens`, json('POST', { days })),
  revokeToken: (id: string) => request<void>(`/api/agents/tokens/${encodeURIComponent(id)}`, json('DELETE')),
}

/** The setting as the files write it. */
export const promptingName = (p: Prompting): string => ({ Ask: 'ask', AskOnce: 'ask-once', DoNotAsk: 'do-not-ask' })[p]

/** What a setting means, in a sentence a person reads beside it. */
export const promptingMeaning = (p: Prompting): string =>
  ({ Ask: 'The person is asked every time before it runs.', AskOnce: 'The person is asked the first time in a conversation; after that it runs.', DoNotAsk: 'It runs without asking.' })[p]

/** A share as a percentage with no decimals, never above what it is (a share over 100% says so). */
export const percent = (share: number): string => `${Math.round(share * 100)}%`

/** The words for what happened to a step or a run, for the record. */
export function eventWord(kind: string): string {
  const words: Record<string, string> = {
    'approval-asked': 'asked', 'approval-approved': 'approved', 'approval-denied': 'denied', 'tool-called': 'ran', 'tool-refused': 'refused', 'tool-failed': 'failed',
    'limit-reached': 'stopped at a limit', stopped: 'stopped', 'context-given': 'was given context', 'skill-loaded': 'loaded a skill', 'policy-loosened': 'loosened the policy', 'policy-changed': 'changed the policy',
    'agent-saved': 'saved the definition', 'session-started': 'started a session', 'model-answered': 'model answered',
  }
  return words[kind] ?? kind
}

/** Groups the record by conversation (or, for an outside agent's steps with none, by person and agent), newest first: one entry per session. */
export function sessions(rows: AuditRow[]): { key: string; person: string; agent: string; agentVersion: string; origin: string; last: string; rows: AuditRow[] }[] {
  const groups = new Map<string, AuditRow[]>()
  for (const row of rows) {
    const key = row.conversationId ?? `${row.origin}:${row.person}:${row.agent}@${row.agentVersion}`
    groups.set(key, [...(groups.get(key) ?? []), row])
  }
  return [...groups.entries()]
    .map(([key, list]) => {
      const ordered = [...list].sort((a, b) => a.occurredAt.localeCompare(b.occurredAt))
      const first = ordered[0]
      return { key, person: first.personName ?? first.person, agent: first.agent, agentVersion: first.agentVersion, origin: first.origin, last: ordered[ordered.length - 1].occurredAt, rows: ordered }
    })
    .sort((a, b) => b.last.localeCompare(a.last))
}

/** Whether a conversation is waiting on its person: a step of it is still pending. */
export const waitingOn = (approvals: Approval[]): Approval | null => approvals.find((a) => a.status === 'pending') ?? null

/** The status of a conversation in words: how its last run ended. */
export const statusWord = (status: string): string =>
  ({ open: 'Ready', completed: 'Finished', 'limit-reached': 'Stopped at a limit', denied: 'A step was not approved', refused: 'The model refused', failed: 'Failed' })[status] ?? status

/** Cost as a short amount; nothing recorded is a dash, not 0. */
export const cost = (value: number): string => (value === 0 ? '-' : value < 0.01 ? '<0.01' : value.toFixed(2))

/** What a person puts in the outside agent's MCP configuration to have its session recorded here and its steps asked in the inbox (`ui mcp --report-to`). The secret is shown once, when it is made; until then the value is a placeholder. */
export function connectCommand(product: string, consoleUrl: string, user: string, token: string | null): { command: string; environment: { name: string; value: string }[] } {
  return {
    command: `${product} ui mcp --ask --report-to ${consoleUrl.replace(/\/+$/, '')}`,
    environment: [{ name: 'DBDATAKIT_CONSOLE_USER', value: user }, { name: 'DBDATAKIT_CONSOLE_TOKEN', value: token ?? '<the token, shown when it is made>' }],
  }
}

/** A token's state in a word: active, revoked or expired. */
export const tokenState = (token: AgentToken): string => (token.revokedAt ? 'revoked' : token.active ? 'active' : 'expired')

/** The reference this console keeps a connection's typed key under (the secret field `key` of `connections/<name>.yml`). */
export const keyReferenceFor = (name: string): string => `secret:dbdatakit:server:connection:${name}:key`

/** A starting file for a provider of a kind: a connection of kind `model-provider` (plan 27a IX01), with the key reference this console keeps a typed key under. */
export function providerTemplate(kind: string, name: string, purpose: 'chat' | 'embeddings' = 'chat'): string {
  // an external model connection: outside agents' MCP clients are registered through it; their model runs outside the console, so it has no address, key or models
  if (kind === 'external') return `schema: connection/2\nkind: model-provider\nname: ${name}\nmodel_provider:\n  provider: external\n  locality: cloud   # or local: where the outside agents' model runs\n`
  const models: Record<string, string> = {
    anthropic: '    - { id: claude-sonnet-4-5, window: 200000, max_output: 8192, price: { input: 3, output: 15 } }',
    openai: '    - { id: gpt-4.1, window: 1000000, max_output: 16384, price: { input: 2, output: 8 } }',
    foundry: '    - { id: gpt-4.1, window: 1000000, max_output: 16384 }',
    ollama: '    - { id: "llama3.1:8b", window: 128000 }',
    'openai-compatible': '    - { id: my-model, window: 32000 }',
  }
  const embeddingModels: Record<string, string> = {
    openai: '    - { id: text-embedding-3-small, window: 8191 }',
    foundry: '    - { id: text-embedding-3-small, window: 8191 }',
    ollama: '    - { id: nomic-embed-text, window: 8192 }',
    'openai-compatible': '    - { id: my-embedding-model, window: 512 }',
  }
  const head = `schema: connection/2\nkind: model-provider\nname: ${name}\n`
  const endpoint = kind === 'foundry' ? 'endpoint: https://<resource>.openai.azure.com/openai/v1\n' : kind === 'openai-compatible' ? 'endpoint: http://localhost:8080/v1\n' : ''
  const signIn = kind === 'ollama' || kind === 'openai-compatible' ? '' : `sign_in:\n  method: api_key\n  key_secret: ${keyReferenceFor(name)}\n`
  const locality = kind === 'openai-compatible' ? '  locality: local\n' : ''
  const forEmbeddings = purpose === 'embeddings'
  const entry = forEmbeddings ? embeddingModels[kind] ?? embeddingModels['openai-compatible'] : models[kind] ?? models['openai-compatible']
  return `${head}${endpoint}${signIn}model_provider:\n  provider: ${kind}\n${forEmbeddings ? '  purpose: embeddings\n' : ''}${locality}  models:\n${entry}\n`
}

/** What a person's use is against the install's limit, in a sentence a screen can show. */
export function againstLimit(used: number, limit: number | null | undefined, what: string): string {
  if (limit === null || limit === undefined || limit <= 0) return `${what}: ${used.toLocaleString()} (no limit set)`
  return `${what}: ${used.toLocaleString()} of ${limit.toLocaleString()} (${Math.round((used / limit) * 100)}%)`
}
