// The secrets overview of a project's connections (Design: DbDataWorkspace/README.md#the-secrets-of-a-projects-connections): every secret reference the
// draft's files name, the Runners its deploys went to, and whether each Runner's store holds each reference. The references are read from the draft's
// files; what a Runner holds is read from the Runner through the console (`/relay/<runner>/api/v1/secrets/overview`, an administrator's call), never
// by the Workspace server, which holds no secret and does not know the Runners.
import { useQueries, useQuery } from '@tanstack/react-query'
import { request } from '@dbdatakit/shell'
import { deployApi, useHostedServer, type DeployRecord } from './deploys'
import { splitProjectKey } from './api'
import { useDraftFiles, type Draft } from './draft'

/** What `GET /api/v1/secrets/overview` answers on a Runner and a Gateway (`SecretsOverview` of `DbDataKit.Secrets.Abstractions`): names, references and dates, never a value. */
export interface SecretsOverview {
  product: string
  provider: string
  secrets: { name: string; reference: string; updated: string | null; used_by: string[] }[]
  references: { reference: string; kind: string; status: 'present' | 'missing' | 'outside'; used_by: string[] }[]
  missing: string[]
  unused: string[]
}

/** The schemes of a secret reference, as `SecretRef` reads them: `secret:` names a secret of the server's store; the others are outside it. */
export const REFERENCE_SCHEMES = ['secret', 'env', 'file', 'dpapi'] as const
export type ReferenceKind = typeof REFERENCE_SCHEMES[number]

/** One place a file of the draft names a reference. */
export interface ReferencePlace { file: string; line: number }

/** A reference the draft names, with every place it is named. */
export interface ProjectReference { reference: string; kind: ReferenceKind; places: ReferencePlace[] }

/** A Runner and channel a deploy of the project put a package on: where the project's references are used. */
export interface SecretTarget { runner: string; runnerName: string; package: string; channel: string }

/** A Runner's overview, or why there is none (not an administrator there, no answer). */
export interface RunnerOverview { runner: string; overview: SecretsOverview | null; problem: string | null }

/** What a Runner says of one reference: `present` (its store holds it), `missing`, `outside` (an environment variable, a file: the Runner cannot say), or `unknown` (no overview). */
export type ReferenceState = 'present' | 'missing' | 'outside' | 'unknown'

/** Where one reference is bound on one Runner: the package and channel the deploy put there, what on the Runner names it, and its state there. */
export interface ReferenceBinding extends SecretTarget { usedBy: string[]; state: ReferenceState; problem: string | null }

/** A line of the overview: the reference, where the draft names it, where it is bound and the worst state among its Runners (`undeployed` when no deploy of the project went to a Runner). */
export interface SecretRow extends ProjectReference { bindings: ReferenceBinding[]; state: ReferenceState | 'undeployed' }

/** The files a reference is read from: the definitions a project keeps (YAML and JSON), not its rendered output or its docs. */
export const isReferenceFile = (path: string) => /\.(ya?ml|json)$/i.test(path) && !path.startsWith('rendered/') && !path.startsWith('.')

const REFERENCE = new RegExp(`(?<![A-Za-z0-9_.-])(${REFERENCE_SCHEMES.join('|')}):([^\\s'",;}\\])]+)`, 'gi')

/** Every reference a file's text names, by line; a comment line (`#`, `//`) names none. A `dpapi:` blob is shown as `dpapi:<blob>`, as the servers' audit shows it. */
export function referencesIn(file: string, text: string): (ReferencePlace & { reference: string; kind: ReferenceKind })[] {
  const found: (ReferencePlace & { reference: string; kind: ReferenceKind })[] = []
  text.replace(/\r\n/g, '\n').split('\n').forEach((line, i) => {
    const trimmed = line.trimStart()
    if (trimmed.startsWith('#') || trimmed.startsWith('//')) return
    for (const m of line.matchAll(REFERENCE)) {
      const kind = m[1]!.toLowerCase() as ReferenceKind
      found.push({ file, line: i + 1, kind, reference: kind === 'dpapi' ? 'dpapi:<blob>' : `${kind}:${m[2]}` })
    }
  })
  return found
}

/** The references of the draft's files, each once with its places, in reference order. */
export function projectReferences(files: readonly { path: string; text: string | undefined }[]): ProjectReference[] {
  const by = new Map<string, ProjectReference>()
  for (const f of files) {
    if (f.text === undefined || !isReferenceFile(f.path)) continue
    for (const r of referencesIn(f.path, f.text)) {
      const row = by.get(r.reference) ?? { reference: r.reference, kind: r.kind, places: [] }
      row.places.push({ file: r.file, line: r.line })
      by.set(r.reference, row)
    }
  }
  return [...by.values()].sort((a, b) => a.reference.localeCompare(b.reference))
}

/** The Runners and channels the project's deploys put a package on, newest deploy first, each once: a refused deploy and one to a Gateway are not one. */
export function secretTargets(deploys: readonly DeployRecord[]): SecretTarget[] {
  const seen = new Set<string>()
  const targets: SecretTarget[] = []
  for (const d of deploys) {
    if (d.outcome !== 'ok' || d.product !== 'runner' || !d.name || !d.channel) continue
    const key = `${d.target}\n${d.name}\n${d.channel}`
    if (seen.has(key)) continue
    seen.add(key)
    targets.push({ runner: d.target, runnerName: d.target_name, package: d.name, channel: d.channel })
  }
  return targets
}

/** What a Runner's overview says of a reference. */
export function stateOn(reference: ProjectReference, overview: SecretsOverview | null): ReferenceState {
  if (!overview) return 'unknown'
  if (reference.kind !== 'secret') return 'outside'
  const name = reference.reference.slice('secret:'.length)
  return overview.secrets.some((s) => s.name === name) ? 'present' : 'missing'
}

const WORST: (ReferenceState | 'undeployed')[] = ['missing', 'unknown', 'outside', 'present', 'undeployed']

/** The overview's lines: each reference of the draft with, per Runner and channel its project was deployed to, what on the Runner names it and whether the Runner holds it; the lines that need somebody first. */
export function secretRows(references: readonly ProjectReference[], targets: readonly SecretTarget[], overviews: readonly RunnerOverview[]): SecretRow[] {
  const rows = references.map((r): SecretRow => {
    const bindings = targets.map((t): ReferenceBinding => {
      const o = overviews.find((x) => x.runner === t.runner)
      const usedBy = o?.overview?.references.find((x) => x.reference === r.reference)?.used_by.filter((u) => u === t.package || u.startsWith(`${t.package}/`)) ?? []
      return { ...t, usedBy, state: stateOn(r, o?.overview ?? null), problem: o?.problem ?? null }
    })
    const state = bindings.length === 0 ? 'undeployed' : WORST.find((w) => bindings.some((b) => b.state === w))!
    return { ...r, bindings, state }
  })
  return rows.sort((a, b) => WORST.indexOf(a.state) - WORST.indexOf(b.state) || a.reference.localeCompare(b.reference))
}

/** A line's state in words, for the overview and the parameter form's choices. */
export function stateWords(state: ReferenceState | 'undeployed'): string {
  switch (state) {
    case 'present': return 'held by the Runner'
    case 'missing': return 'missing on the Runner'
    case 'outside': return 'outside the Runner\'s store (an environment variable or a file there)'
    case 'unknown': return 'not known: the Runner did not answer'
    case 'undeployed': return 'not deployed to a Runner yet'
  }
}

/** Reads a Runner's overview through the console; a refusal (not an administrator of the Runner) or no answer is the line's problem, never the page's. */
export async function readOverview(runner: string): Promise<RunnerOverview> {
  try {
    return { runner, overview: await request<SecretsOverview>(`/relay/${encodeURIComponent(runner)}/api/v1/secrets/overview`), problem: null }
  } catch (error) {
    return { runner, overview: null, problem: error instanceof Error ? error.message : 'No answer' }
  }
}

/** The overview of the draft's references: its files (with the unsaved edits), the project's deploys from the console, and each Runner's overview. */
export function useProjectSecrets(draft: Draft) {
  const server = useHostedServer()
  const paths = draft.paths.filter(isReferenceFile)
  const files = useDraftFiles(paths)
  const references = projectReferences(files)
  const deploys = useQuery({
    queryKey: ['console', 'deploys', server, draft.project, 'secrets'],
    queryFn: () => deployApi.deploys({ workspaceServer: server!, ...splitProjectKey(draft.project) }),
    enabled: server !== null,
  })
  const targets = secretTargets(deploys.data ?? [])
  const runners = [...new Set(targets.map((t) => t.runner))]
  const overviews = useQueries({ queries: runners.map((runner) => ({ queryKey: ['console', 'secrets-overview', runner], queryFn: () => readOverview(runner), staleTime: 30_000 })) })
  const read = overviews.map((o) => o.data).filter((o): o is RunnerOverview => o !== undefined)
  return {
    rows: secretRows(references, targets, read),
    loading: files.some((f) => f.loading) || deploys.isLoading || overviews.some((o) => o.isLoading),
    error: deploys.error,
    hosted: server !== null,
  }
}
