import { useState } from 'react'
import { Link as ConsoleLink } from 'react-router-dom'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { ErrorBanner, isProduction, SUCCEEDED, useReleaseChannels } from '@dbdatakit/shell'
import type { BindingTestAnswer, StagedRun, StagedRunStarted } from '../api'
import { deployApi, OPERATIONS_ROUTE, refusedConsumersOf, useRunnerVersion, type RefusedConsumer } from '../deploys'
import { connectionsOf, replicationsOf } from '../syncSchemas'
import { followStagedRun } from './SyncProvisioningPanel'
import { awaitedAnswer } from '../authoringReads'
import { NewestChecks } from './AuthoringReads'
import { ReadsProduction, RunnerWarning } from './ProductionReadWarning'
import { findingsSummary, PREFLIGHT_STEP, PREFLIGHT_TASK, PreflightFindings, preflightFindingsOf } from './PreflightCard'
import { PROJECT_KIND } from '../projectKinds'

/** The task a replication is on a Runner (`RunnerTaskNames.Of`): lower case, what a task name does not take made a dash, no leading dash or underscore, at most 64. */
export const syncTaskOf = (replication: string): string =>
  [...replication.toLowerCase()].map((c) => (/[a-z0-9_-]/.test(c) ? c : '-')).join('').replace(/^[-_]+/, '').slice(0, 64)

/** The table mappings of a replication of the draft, by name. */
export const mappingsOfReplication = (paths: readonly string[], replication: string): string[] =>
  paths.map((p) => new RegExp(`^config/replications/${replication.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}/table-mappings/([^/]+)\\.ya?ml$`, 'i').exec(p)?.[1]).filter((n): n is string => !!n).sort()

/** How a person asks a bulk load to be divided: the mapping's own default segmenting, the whole table, or an automatic range of a column in a number of buckets (the drain divides it against the source, plan 33 SC22l). */
export type Segmenting = { how: 'default' } | { how: 'full' } | { how: 'auto'; column: string; buckets: number }

/** Why a segmenting cannot be asked for, or null. */
export function segmentingProblem(s: Segmenting): string | null {
  if (s.how !== 'auto') return null
  if (s.column.trim() === '') return 'Name the column whose range is divided.'
  if (!Number.isInteger(s.buckets) || s.buckets < 2 || s.buckets > 1000) return 'The number of buckets is a whole number from 2 to 1000.'
  return null
}

/** The `requests` input of a drain for a person's bulk load (`DrainRequest`, `segments` as `SegmentSerializer` writes them; `[]` is the mapping's default segmenting). */
export function bulkLoadRequests(mapping: string, s: Segmenting): string {
  const segments = s.how === 'full' ? [{ mode: 'full' }] : s.how === 'auto' ? [{ mode: 'auto', column: s.column.trim(), bucketCount: s.buckets }] : []
  return JSON.stringify([{ kind: 'BulkLoad', mapping, segments: JSON.stringify(segments) }])
}

/** The console's addresses of a Runner's screens: its tasks, its runs of a package, one run. */
export const runnerScreens = (instance: string, pkg: string) => ({
  tasks: `/servers/${encodeURIComponent(instance)}/?package=${encodeURIComponent(pkg)}`,
  runs: `/servers/${encodeURIComponent(instance)}/runs?package=${encodeURIComponent(pkg)}`,
  run: (id: string) => `/servers/${encodeURIComponent(instance)}/runs?run=${encodeURIComponent(id)}`,
})

/** The slot a Sync connection is in its package on a Runner (`ReplicationSetPackage.SlotNameOf`): lower case, what is not a letter, digit or `_` made `_`, `c_` before a name that does not start with a letter, at most 64. */
export function syncSlotOf(connection: string): string {
  let name = connection.toLowerCase().replace(/[^a-z0-9_]/g, '_')
  if (name.length === 0 || !/^[a-z]/.test(name)) name = 'c_' + name
  return name.slice(0, 64)
}

/** A connection's line on the Runs tab: Test tries the login the published channel binds to its slot, on the Runner (plan 33 SC22h), and says how far it got. */
function ConnectionTestRow({ connection, onTest, busy, answer, error }: { connection: string; onTest: () => void; busy: boolean; answer?: BindingTestAnswer; error?: string }) {
  return (
    <div className="grid-row" style={{ gap: 8, alignItems: 'center', flexWrap: 'wrap' }} data-testid="wsp-runs-connection" data-name={connection}>
      <span className="mono" style={{ minWidth: 120 }}>{connection}</span>
      <span className="hint mono">slot {syncSlotOf(connection)}</span>
      <button type="button" className="btn btn-sm" disabled={busy} data-testid="wsp-runs-test-connection" onClick={onTest}>Test</button>
      {answer && <span className={answer.ok ? 'hint' : 'error'} data-testid="wsp-runs-test-result" data-ok={answer.ok} data-step={answer.step}>{answer.ok ? 'Works' : `Stopped at ${answer.step}`}: {answer.message}</span>}
      {error && <span className="error" data-testid="wsp-runs-test-error">{error}</span>}
    </div>
  )
}

/** The database-facing views of a Build project, read-only manual tasks of its package: each runs the command of its name on the Runner (`semantic_check` runs `connection check`) and records its JSON document as the step `view-result`. */
export const BUILD_VIEWS = ['tests', 'status', 'compare', 'inspect', 'monitor', 'semantic_check', 'key_map_show'] as const
export type BuildView = typeof BUILD_VIEWS[number]
export const isBuildView = (task: string): task is BuildView => (BUILD_VIEWS as readonly string[]).includes(task)

/** The inputs a view takes, as the package declares them (`BuildViews.InputsOf`); the first are required where marked. */
export const VIEW_INPUTS: Record<BuildView, { name: string; label: string; required?: boolean; check?: boolean }[]> = {
  tests: [{ name: 'tests', label: 'tests (comma separated; blank: all)' }, { name: 'tags', label: 'tags' }, { name: 'kind', label: 'kind (metadata, model)' }],
  status: [{ name: 'connection', label: 'connection', required: true }, { name: 'plan', label: 'refresh plan (optional)' }],
  compare: [
    { name: 'connection', label: 'connection', required: true }, { name: 'table', label: 'schema.table', required: true }, { name: 'against', label: 'against schema.table' },
    { name: 'against_schema', label: 'against schema' }, { name: 'against_connection', label: 'against connection' }, { name: 'key', label: 'key columns' }, { name: 'columns', label: 'only columns' }, { name: 'exclude_columns', label: 'leave out columns' },
  ],
  inspect: [{ name: 'connection', label: 'connection', required: true }],
  monitor: [
    { name: 'connection', label: 'connection', required: true }, { name: 'plan', label: 'refresh plan (optional)' }, { name: 'last', label: 'rows of each history' },
    { name: 'lane', label: 'lane (deploy, refresh)' }, { name: 'event', label: 'event id' }, { name: 'attention', label: 'only what needs attention', check: true },
  ],
  semantic_check: [{ name: 'connection', label: 'connection', required: true }, { name: 'show_values', label: 'read values', check: true }, { name: 'limit', label: 'how many of each' }],
  key_map_show: [
    { name: 'connection', label: 'connection', required: true }, { name: 'key', label: 'key', required: true }, { name: 'value', label: 'integer' }, { name: 'contains', label: 'business key contains' },
    { name: 'show_values', label: 'read values', check: true }, { name: 'limit', label: 'how many mappings' },
  ],
}

/** Why a view cannot be started with these inputs, or null. */
export function viewProblem(view: BuildView, inputs: Record<string, string>): string | null {
  const missing = VIEW_INPUTS[view].filter((i) => i.required && !(inputs[i.name] ?? '').trim()).map((i) => i.label)
  if (missing.length > 0) return `Fill in: ${missing.join(', ')}.`
  if (view === 'compare' && !inputs.against?.trim() && !inputs.against_schema?.trim() && !inputs.against_connection?.trim()) return 'Say what it is compared with: another table, schema or connection.'
  return null
}

/** The document a view recorded (`view-result`): the command's JSON, or its head when it was too large. */
export interface ViewResult { view?: string; exit_code?: number; document?: unknown; truncated?: boolean; bytes?: number; head?: string }
export const viewResultOf = (run: StagedRun): ViewResult | null => ((run.steps ?? []).map((s) => s.result as ViewResult | null).filter((r): r is ViewResult => !!r && typeof r === 'object' && 'view' in r).pop() ?? null)

/**
 * A view run with **read values** ticked (`show_values`): the Runner answers the values to the person who started it and records only the counts, so the document shown is the run's answer, in place of the one the run
 * recorded. Design: docs/authoring-metadata.md#rows-and-trials-are-answered-never-kept
 */
async function askedWithValues(deploy: string, task: string, inputs: Record<string, string>, intervalMs = 2000): Promise<{ runId: string; warning?: string | null; run: StagedRun }> {
  const answered = await awaitedAnswer<ViewResult>(deploy, task, inputs, intervalMs, { served: true })
  const runId = answered.run_id
  const run = await followStagedRun(() => deployApi.runOf(deploy, runId, 'view-result'))
  return { runId, warning: answered.warning, run: { ...run, steps: [{ key: 'view-result', started: run.started, completed: run.finished, result: answered.answer }] } }
}

/** A view's line: its inputs and Run; the command runs on the Runner with the bound read logins. */
function BuildViewRow({ view, connections, deploy, busy, onRun }: { view: BuildView; connections: string[]; deploy: string; busy: boolean; onRun: (inputs: Record<string, string>) => void }) {
  const [inputs, setInputs] = useState<Record<string, string>>(view === 'tests' ? {} : { connection: connections[0] ?? '' })
  const problem = viewProblem(view, inputs)
  return (
    <div className="grid-row" style={{ gap: 8, flexWrap: 'wrap', alignItems: 'center' }} data-testid="wsp-runs-view" data-task={view}>
      <span className="mono" style={{ minWidth: 80 }}>{view}</span>
      {VIEW_INPUTS[view].map((i) => i.check
        ? <label key={i.name} className="hint"><input type="checkbox" checked={inputs[i.name] === 'true'} onChange={(e) => setInputs({ ...inputs, [i.name]: e.target.checked ? 'true' : 'false' })} data-testid={`wsp-runs-view-${i.name}`} /> {i.label}</label>
        : <input key={i.name} className="input mono" style={{ width: 150 }} aria-label={i.label} placeholder={i.label} value={inputs[i.name] ?? ''} onChange={(e) => setInputs({ ...inputs, [i.name]: e.target.value })} data-testid={`wsp-runs-view-${i.name}`} />)}
      <button type="button" className="btn btn-sm" disabled={busy || problem !== null} data-testid="wsp-runs-view-run" onClick={() => onRun(Object.fromEntries(Object.entries(inputs).filter(([, v]) => v.trim() !== '')))}>Run</button>
      {problem && <span className="hint" data-testid="wsp-runs-why">{problem}</span>}
      <ReadsProduction deploy={deploy} task={view} served testid="wsp-runs-reads-production" />
    </div>
  )
}

/**
 * The person-driven writes of a Build project the Runs tab offers, tasks of its operations package (`BuildOperations`): apply a plan, acknowledge a block, load sample data and load the seeds, with their inputs as the package declares
 * them (`BuildOperations.InputsOf`). Each records its document as the step `operation-result`. The package also has `init`, `publish` and `key_map_repair`, which the Runner's screens start.
 */
export const BUILD_OPERATIONS = ['apply_plan', 'ack', 'sample_data', 'seeds'] as const
export type BuildOperation = typeof BUILD_OPERATIONS[number]
export const OPERATION_STEP = 'operation-result'

/** The task that applies a plan: the statements the person approves are the plan's text. */
export const APPLY_PLAN = 'apply_plan'

/**
 * The operations that create, alter or drop tables (`BuildOperations.ChangesStructure`): each runs only the statements the person approved, after a dry run with the same inputs. Those of `apply_plan` are the plan's text, and its dry run
 * records the columns the plan takes away, which the console checks with the Gateways linked with the Runner before Apply is queued; those of `sample_data` and `seeds` are what the dry run reported (`statementText`).
 */
export const DDL_OPERATIONS: readonly BuildOperation[] = ['apply_plan', 'sample_data', 'seeds']

export const OPERATION_INPUTS: Record<BuildOperation, { name: string; label: string; required?: boolean; check?: boolean; long?: boolean }[]> = {
  apply_plan: [
    { name: 'connection', label: 'connection', required: true }, { name: 'plan', label: 'plan id', required: true }, { name: 'plan_text', label: 'the plan\'s text (its statements)', required: true, long: true },
    { name: 'allow_risky', label: 'allow risky steps', check: true }, { name: 'allow_destructive', label: 'objects whose destructive steps are allowed' }, { name: 'allow_consumers', label: 'readers confirmed to lose a column' },
  ],
  ack: [{ name: 'connection', label: 'connection', required: true }, { name: 'kind', label: 'kind (drift, definition, history)', required: true }, { name: 'name', label: 'object, model or model.column', required: true }, { name: 'reason', label: 'why', required: true }],
  sample_data: [{ name: 'connection', label: 'connection', required: true }, { name: 'seed', label: 'seed' }, { name: 'scale', label: 'scale' }, { name: 'replace', label: 'replace tables that exist', check: true }, { name: 'confirm_replace', label: 'tables whose rows may be replaced' }],
  seeds: [{ name: 'connection', label: 'connection', required: true }],
}

/** Why an operation cannot be started with these inputs, or null. */
export function operationProblem(task: BuildOperation, inputs: Record<string, string>): string | null {
  const missing = OPERATION_INPUTS[task].filter((i) => i.required && !(inputs[i.name] ?? '').trim()).map((i) => i.label)
  return missing.length > 0 ? `Fill in: ${missing.join(', ')}.` : null
}

/** The document an operation recorded (`operation-result`). */
export interface OperationResult { operation?: string; exit_code?: number; document?: unknown; truncated?: boolean; bytes?: number; head?: string; statementText?: string }

/** The statements a dry run of an operation reported, with the deploy, the inputs it ran with and the run: what the person approves to run that version with the same inputs. */
export interface DryRunStatements { deploy?: string; task: string; inputs: string; statements: string; run?: string }

/** The key of an operation's inputs, so a dry run's statements are offered only for the inputs they were read with. */
export const inputsKey = (inputs: Record<string, string>): string => JSON.stringify(Object.entries(inputs).filter(([, v]) => v.trim() !== '').sort(([a], [b]) => a.localeCompare(b)))
/** The key of the inputs a dry run of `task` answers for: those of `apply_plan` leave out the readers confirmed, which the console reads at Apply, so confirming one needs no new dry run. */
export const dryRunKey = (task: string, inputs: Record<string, string>): string =>
  inputsKey(task === APPLY_PLAN ? Object.fromEntries(Object.entries(inputs).filter(([name]) => name !== ALLOW_CONSUMERS)) : inputs)

/** The input of `apply_plan` that names the readers confirmed to lose a column, comma separated (`ApplyPlanContract.AllowInput`). */
export const ALLOW_CONSUMERS = 'allow_consumers'

/** The inputs with `allow` added to the readers confirmed, once. */
export const withAllowed = (inputs: Record<string, string>, allow: string): Record<string, string> => {
  const allowed = (inputs[ALLOW_CONSUMERS] ?? '').split(',').map((a) => a.trim()).filter((a) => a !== '')
  return { ...inputs, [ALLOW_CONSUMERS]: [...allowed.filter((a) => a !== allow), allow].join(',') }
}

/** What a reader the apply waits for is, in words: the page 'sales' in channel test, served by Edge gateway, and what it reads that the plan takes away. */
export const refusedConsumerLine = (c: RefusedConsumer): string =>
  c.name ? `the ${c.kind ?? 'reader'} '${c.name}' in channel ${c.channel ?? '?'}, served by ${c.gateways.join(' and ')}, reads a column the plan takes away (${c.change})`
    : `${c.gateways.join(' and ')} did not give the nodes it serves, so what reads the columns the plan takes away there is not known (${c.change})`

export const operationResultOf = (run: StagedRun): OperationResult | null =>
  ((run.steps ?? []).map((s) => s.result as OperationResult | null).filter((r): r is OperationResult => !!r && typeof r === 'object' && 'operation' in r).pop() ?? null)

/**
 * An operation's line: its inputs, a dry run, and the run itself, both of the version `deploy` put on the Runner, served or not. An operation that creates, alters or drops tables runs only after a dry run with these inputs (`read`) and after the
 * person ticks that they read its statements; the console then signs them with the run and the task runs exactly those. For `apply_plan` they are the plan's text, and Apply names its dry run, so the console asks the compatibility check
 * which nodes read a column the plan takes away; a reader that does (`refused`) is shown here with **Confirm**, which adds it to the readers confirmed. For `sample_data` and `seeds` they are the ones the dry run reported, shown here.
 */
export function OperationRow({ task, connections, deploy, busy, read, refused = [], onRun }: {
  task: BuildOperation; connections: string[]; deploy?: string; busy: boolean; read?: DryRunStatements | null; refused?: RefusedConsumer[]
  onRun: (inputs: Record<string, string>, options: { dryRun?: boolean; statements?: string; checkedRun?: string }) => void
}) {
  const [inputs, setInputs] = useState<Record<string, string>>({ connection: connections[0] ?? '' })
  const [approved, setApproved] = useState(false)
  const given = () => Object.fromEntries(Object.entries(inputs).filter(([, v]) => v.trim() !== ''))
  const ddl = DDL_OPERATIONS.includes(task)
  const dryRun = ddl && read && read.deploy === deploy && read.task === task && read.inputs === dryRunKey(task, inputs) ? read : null
  const readNow = dryRun?.statements ?? null
  const problem = operationProblem(task, inputs) ?? (ddl && dryRun === null
    ? task === APPLY_PLAN ? 'Run the dry run first: it reads which columns the plan takes away, and Apply asks which nodes read them.' : 'Run the dry run first: Apply runs the statements it reports, once you approve them.'
    : null)
  const statements = task === APPLY_PLAN ? inputs.plan_text ?? '' : readNow ?? ''
  const dryProblem = operationProblem(task, inputs)
  return (
    // a wrapping row, not a fixed-height grid row: the plan's text, the approval and the readers the apply waits for take lines of their own
    <div className="row" style={{ gap: 8, flexWrap: 'wrap', alignItems: 'center', padding: '6px 0' }} data-testid="wsp-runs-operation" data-task={task}>
      <span className="mono" style={{ minWidth: 100 }}>{task}</span>
      {OPERATION_INPUTS[task].map((i) => i.check
        ? <label key={i.name} className="hint"><input type="checkbox" checked={inputs[i.name] === 'true'} onChange={(e) => setInputs({ ...inputs, [i.name]: e.target.checked ? 'true' : 'false' })} data-testid={`wsp-runs-operation-${i.name}`} /> {i.label}</label>
        : i.long
          ? <textarea key={i.name} className="input mono" rows={4} style={{ width: '100%' }} aria-label={i.label} placeholder={i.label} value={inputs[i.name] ?? ''} onChange={(e) => { setInputs({ ...inputs, [i.name]: e.target.value }); setApproved(false) }} data-testid={`wsp-runs-operation-${i.name}`} />
          : <input key={i.name} className="input mono" style={{ width: 150 }} aria-label={i.label} placeholder={i.label} value={inputs[i.name] ?? ''} onChange={(e) => setInputs({ ...inputs, [i.name]: e.target.value })} data-testid={`wsp-runs-operation-${i.name}`} />)}
      <button type="button" className="btn btn-sm" disabled={busy || dryProblem !== null} data-testid="wsp-runs-operation-dry-run" onClick={() => { setApproved(false); onRun(given(), { dryRun: true }) }}>Dry run</button>
      {readNow !== null && task !== APPLY_PLAN && (
        <pre className="mono" style={{ width: '100%', maxHeight: 200, overflow: 'auto', whiteSpace: 'pre-wrap' }} data-testid="wsp-runs-operation-statements">{readNow || 'No table is created: every table exists.'}</pre>
      )}
      {ddl && dryRun !== null && <label className="hint"><input type="checkbox" checked={approved} onChange={(e) => setApproved(e.target.checked)} data-testid="wsp-runs-operation-approve" /> {task === APPLY_PLAN ? 'I read the plan\'s statements and approve them' : 'I read the statements above and approve them'}</label>}
      <button type="button" className="btn btn-sm" disabled={busy || problem !== null || (ddl && !approved)} data-testid="wsp-runs-operation-run"
        onClick={() => onRun(given(), ddl ? { statements, ...(task === APPLY_PLAN && dryRun?.run ? { checkedRun: dryRun.run } : {}) } : {})}>{ddl ? 'Apply' : 'Run'}</button>
      {problem && <span className="hint" data-testid="wsp-runs-why">{problem}</span>}
      {refused.length > 0 && (
        <div style={{ width: '100%' }} data-testid="wsp-runs-consumers">
          <div className="hint">The console held the apply: each of these reads a column the plan takes away. Publish it without the column first, or confirm each to go ahead anyway (the confirmation is recorded), then Apply again.</div>
          {refused.map((c) => (
            <div key={c.allow} className="row" style={{ gap: 8, alignItems: 'center' }} data-testid="wsp-runs-consumer" data-allow={c.allow}>
              <span className="error">{refusedConsumerLine(c)}</span>
              <button type="button" className="btn btn-sm" disabled={(inputs[ALLOW_CONSUMERS] ?? '').split(',').map((a) => a.trim()).includes(c.allow)} data-testid="wsp-runs-consumer-allow"
                onClick={() => setInputs(withAllowed(inputs, c.allow))}>Confirm {c.name ? `${c.name}@${c.channel ?? '?'}` : c.allow}</button>
            </div>
          ))}
        </div>
      )}
      <ReadsProduction deploy={deploy} task={task} testid="wsp-runs-reads-production" />
    </div>
  )
}

/** The connections of a Build draft (`connections/<name>.yaml`). */
export const buildConnectionsOf = (paths: readonly string[]): string[] =>
  paths.map((p) => /^connections\/([^/]+)\.ya?ml$/i.exec(p)?.[1]).filter((n): n is string => !!n).sort()

/** The task that evaluates a package's checks again (plan 35 I3a, `QualityCheckTask`): read only, its results recorded on the Runner, a block cleared when the checks pass; the step `check-result` holds its document. */
export const CHECK_TASK = 'check'
export const CHECK_STEP = 'check-result'

/** One check of a re-check's document. */
export interface CheckLine { dataset: string; name?: string; check: string; kind?: string; severity?: string; status: 'pass' | 'fail' | 'error'; measured?: number | null; threshold?: number | null; sample_keys?: string[]; message?: string | null; blocking?: boolean }

/** The document the `check` task recorded. */
export interface CheckResult { task: 'check'; dataset?: string | null; datasets?: number; evaluated: number; passed: number; failed: number; errors: number; blocking: number; notes?: string[]; results?: CheckLine[]; truncated?: boolean }
export const checkResultOf = (run: StagedRun): CheckResult | null =>
  ((run.steps ?? []).map((s) => s.result as CheckResult | null).filter((r): r is CheckResult => !!r && typeof r === 'object' && (r as { task?: unknown }).task === CHECK_TASK).pop() ?? null)

/** The line under a re-check: the counts and whether anything still blocks. */
export function checkSummary(r: CheckResult): string {
  if (r.evaluated === 0) return 'No check was evaluated.'
  const counts = `${r.evaluated} check${r.evaluated === 1 ? '' : 's'}: ${r.passed} passed, ${r.failed} failed, ${r.errors} could not run.`
  return r.blocking > 0
    ? `${counts} ${r.blocking} still block${r.blocking === 1 ? 's' : ''} what depends on ${r.blocking === 1 ? 'its dataset' : 'their datasets'}: fix the data, then re-check again.`
    : `${counts} Nothing blocks: the next refresh loads what was waiting.`
}

/** The re-check's line: an optional dataset (a model's name; blank: every model with checks) and Re-check. */
function CheckRow({ deploy, busy, onRun }: { deploy: string; busy: boolean; onRun: (inputs: Record<string, string>) => void }) {
  const [dataset, setDataset] = useState('')
  return (
    <div className="grid-row" style={{ gap: 8, flexWrap: 'wrap', alignItems: 'center' }} data-testid="wsp-runs-check">
      <span className="mono" style={{ minWidth: 80 }}>{CHECK_TASK}</span>
      <input className="input mono" style={{ width: 220 }} aria-label="dataset" placeholder="model (blank: every model with checks)" value={dataset} onChange={(e) => setDataset(e.target.value)} data-testid="wsp-runs-check-dataset" />
      <button type="button" className="btn btn-sm" disabled={busy} data-testid="wsp-runs-recheck" onClick={() => onRun(dataset.trim() ? { dataset: dataset.trim() } : {})}>Re-check</button>
      <span className="hint">Evaluates the checks again, read only, and clears a block when they pass; nothing is loaded.</span>
      <ReadsProduction deploy={deploy} task={CHECK_TASK} served testid="wsp-runs-reads-production" />
    </div>
  )
}

/** The preflight's line: Re-check runs it on the version the channel serves, read only, and its findings come back here. */
function PreflightRow({ deploy, busy, onRun }: { deploy: string; busy: boolean; onRun: () => void }) {
  return (
    <div className="grid-row" style={{ gap: 8, flexWrap: 'wrap', alignItems: 'center' }} data-testid="wsp-runs-preflight">
      <span className="mono" style={{ minWidth: 80 }}>{PREFLIGHT_TASK}</span>
      <button type="button" className="btn btn-sm" disabled={busy} data-testid="wsp-runs-preflight-recheck" onClick={onRun}>Re-check</button>
      <span className="hint">Checks, read only, what would stand in the way of the published version on its databases; the console runs it before it serves a version in production.</span>
      <ReadsProduction deploy={deploy} task={PREFLIGHT_TASK} served testid="wsp-runs-reads-production" />
    </div>
  )
}

/** A pass a drain recorded (`PassRecord`, the step `pass-record`): what the run did to each mapping. */
interface PassStep { mapping?: string; kind?: string; segment?: string | null; status?: string; rowsRead?: number; rowsWritten?: number; summary?: string | null; failureKind?: string | null }
export const passesOf = (run: StagedRun): PassStep[] => (run.steps ?? []).map((s) => (s.result ?? {}) as PassStep).filter((p) => !!p.mapping)

interface Started { started: StagedRunStarted; run: StagedRun; deploy: string; values?: boolean }

function RunLine({ result, instance }: { result: Started; instance: string | null }) {
  const { run, started } = result
  return (
    <div className="card flush" style={{ marginTop: 8, padding: '6px 10px' }} data-testid="wsp-runs-result" data-outcome={run.outcome}>
      <div>
        Run <span className="mono">{run.id}</span> of {started.task}: <span className={run.outcome === SUCCEEDED ? '' : 'error'}>{run.finished ? run.outcome : `${run.outcome}, not ended yet`}</span>
        {instance && <> (<ConsoleLink to={runnerScreens(instance, started.package).run(run.id)} data-testid="wsp-runs-run-link">the run and its log on {started.target}</ConsoleLink>)</>}
      </div>
      {run.failure && <div className="error" data-testid="wsp-runs-failure">{run.failure.message}</div>}
      {operationResultOf(run) && (
        <details open data-testid="wsp-runs-operation-result">
          <summary className="hint">{operationResultOf(run)!.truncated ? `The document of ${operationResultOf(run)!.operation} was ${operationResultOf(run)!.bytes} bytes; its head is kept` : `The document of ${operationResultOf(run)!.operation} (exit code ${operationResultOf(run)!.exit_code})`}</summary>
          <pre className="mono" style={{ maxHeight: 360, overflow: 'auto', whiteSpace: 'pre-wrap' }}>{operationResultOf(run)!.truncated ? operationResultOf(run)!.head : JSON.stringify(operationResultOf(run)!.document, null, 2)}</pre>
        </details>
      )}
      {viewResultOf(run) && (
        <details open data-testid="wsp-runs-view-result">
          <summary className="hint">{viewResultOf(run)!.truncated ? `The document of ${viewResultOf(run)!.view} was ${viewResultOf(run)!.bytes} bytes; its head is kept` : `The document of ${viewResultOf(run)!.view} (exit code ${viewResultOf(run)!.exit_code})`}</summary>
          {result.values && <div className="hint" data-testid="wsp-runs-values">The values are shown here and kept nowhere; the run records the counts.</div>}
          <pre className="mono" style={{ maxHeight: 360, overflow: 'auto', whiteSpace: 'pre-wrap' }}>{viewResultOf(run)!.truncated ? viewResultOf(run)!.head : JSON.stringify(viewResultOf(run)!.document, null, 2)}</pre>
        </details>
      )}
      {checkResultOf(run) && (
        <div data-testid="wsp-runs-check-result" data-blocking={checkResultOf(run)!.blocking}>
          <div className={checkResultOf(run)!.blocking > 0 ? 'error' : 'hint'} data-testid="wsp-runs-check-summary">{checkSummary(checkResultOf(run)!)}</div>
          {(checkResultOf(run)!.notes ?? []).map((n, i) => <div key={i} className="hint">{n}</div>)}
          {(checkResultOf(run)!.results ?? []).length > 0 && (
            <table className="table">
              <thead><tr><th>Dataset</th><th>Check</th><th>Result</th><th>Measure</th><th>Blocks</th></tr></thead>
              <tbody>
                {checkResultOf(run)!.results!.map((c, i) => (
                  <tr key={i} data-testid="wsp-runs-check-line" data-status={c.status}>
                    <td className="mono">{c.name ?? c.dataset}</td>
                    <td className="mono">{c.check}{c.severity ? ` (${c.severity})` : ''}</td>
                    <td className={c.status === 'pass' ? '' : 'error'}>{c.status}{c.message ? `: ${c.message}` : ''}</td>
                    <td>{c.measured ?? '-'}{c.threshold != null ? ` (allowed ${c.threshold})` : ''}{c.sample_keys && c.sample_keys.length > 0 ? `; for example ${c.sample_keys.slice(0, 3).join(' | ')}` : ''}</td>
                    <td>{c.blocking ? 'yes' : 'no'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
          {checkResultOf(run)!.truncated && <div className="hint">The document was cut to fit; the Quality page has every result.</div>}
        </div>
      )}
      {preflightFindingsOf(run) && (
        <div data-testid="wsp-runs-preflight-result" data-errors={preflightFindingsOf(run)!.filter((f) => f.severity === 'error').length}>
          <div className={preflightFindingsOf(run)!.some((f) => f.severity === 'error') ? 'error' : 'hint'} data-testid="wsp-runs-preflight-summary">{findingsSummary(preflightFindingsOf(run)!)}</div>
          <PreflightFindings findings={preflightFindingsOf(run)!} />
        </div>
      )}
      {passesOf(run).map((p, i) => (
        <div key={i} className={p.status === 'Succeeded' ? 'hint' : 'error'} data-testid="wsp-runs-pass">
          {p.mapping}{p.segment ? ` (${p.segment})` : ''}: {p.kind} {p.status}, {p.rowsRead ?? 0} read, {p.rowsWritten ?? 0} written{p.failureKind ? ` (${p.failureKind})` : ''}{p.summary ? `: ${p.summary}` : ''}
        </div>
      ))}
    </div>
  )
}

/** The set's trial task (`ReplicationSetPackage.TrialTask`). */
export const TRIAL_TASK = 'trial'

/**
 * Why a trial of this many rows cannot be asked for, or null. The most rows a trial writes is the task's own limit (`TrialTasks.MaxRows`): a run asked
 * for more fails at once, and its failure names the limit.
 */
export function trialProblem(rows: string): string | null {
  return /^\d+$/.test(rows.trim()) && Number(rows.trim()) >= 1 ? null : 'A trial writes a whole number of rows, at least 1, into each table.'
}

/** The inputs of a trial of a replication: every mapping, or the one chosen. */
export const trialInputs = (replication: string, rows: string, mapping: string): Record<string, string> => ({ replication, rows: rows.trim(), mapping })

/** A replication's line: run now, a bulk load of one of its mappings as asked, divided by the drain, and a trial of a few rows into the connections the channel binds. */
function ReplicationRow({ replication, mappings, deploy, busy, onRun, trial, production }: {
  replication: string; mappings: string[]; deploy: string; busy: boolean; onRun: (task: string, inputs: Record<string, string>) => void
  /** The published version has the trial task; `production` names the channel when it is a production one. */
  trial: boolean; production: string | null
}) {
  const [mapping, setMapping] = useState('')
  const [rows, setRows] = useState('100')
  const [trialMapping, setTrialMapping] = useState('')
  const [how, setHow] = useState<'default' | 'full' | 'auto'>('default')
  const [column, setColumn] = useState('')
  const [buckets, setBuckets] = useState('8')
  const chosen = mapping !== '' && mappings.includes(mapping) ? mapping : (mappings[0] ?? '')
  const segmenting: Segmenting = how === 'auto' ? { how, column, buckets: Number(buckets) } : { how }
  const problem = chosen === '' ? 'The replication has no table mapping.' : segmentingProblem(segmenting)
  const task = syncTaskOf(replication)
  return (
    <div className="grid-row" style={{ gap: 8, flexWrap: 'wrap', alignItems: 'center' }} data-testid="wsp-runs-replication" data-task={task}>
      <span className="mono" style={{ minWidth: 120 }}>{replication}</span>
      <button type="button" className="btn btn-sm" disabled={busy} data-testid="wsp-runs-run-now" onClick={() => onRun(task, { run_all: 'true' })}>Run now</button>
      <span className="hint">Bulk load</span>
      <select className="input mono" aria-label="Mapping" value={chosen} onChange={(e) => setMapping(e.target.value)} data-testid="wsp-runs-mapping">{mappings.map((m) => <option key={m} value={m}>{m}</option>)}</select>
      <select className="input" aria-label="Segmenting" value={how} onChange={(e) => setHow(e.target.value as 'default' | 'full' | 'auto')} data-testid="wsp-runs-segmenting">
        <option value="default">its default segmenting</option>
        <option value="full">the whole table</option>
        <option value="auto">a column's range, divided</option>
      </select>
      {how === 'auto' && <>
        <input className="input mono" style={{ width: 110 }} aria-label="Column" placeholder="column" value={column} onChange={(e) => setColumn(e.target.value)} data-testid="wsp-runs-column" />
        <input className="input mono" style={{ width: 60 }} aria-label="Buckets" value={buckets} onChange={(e) => setBuckets(e.target.value)} data-testid="wsp-runs-buckets" />
      </>}
      <button type="button" className="btn btn-sm" disabled={busy || problem !== null} data-testid="wsp-runs-bulk-load" onClick={() => onRun(task, { requests: bulkLoadRequests(chosen, segmenting) })}>Load</button>
      {problem && <span className="hint" data-testid="wsp-runs-why">{problem}</span>}
      <ReadsProduction deploy={deploy} task={task} served testid="wsp-runs-reads-production" />
      {trial && <>
        <span className="hint">Trial</span>
        <input className="input mono" style={{ width: 80 }} aria-label="Rows" value={rows} onChange={(e) => setRows(e.target.value)} data-testid="wsp-runs-trial-rows" />
        <select className="input mono" aria-label="Trial mapping" value={trialMapping} onChange={(e) => setTrialMapping(e.target.value)} data-testid="wsp-runs-trial-mapping">
          <option value="">every mapping</option>
          {mappings.map((m) => <option key={m} value={m}>{m}</option>)}
        </select>
        <button type="button" className="btn btn-sm" disabled={busy || trialProblem(rows) !== null} data-testid="wsp-runs-trial"
          onClick={() => onRun(TRIAL_TASK, trialInputs(replication, rows, trialMapping))}>Try</button>
        {trialProblem(rows) && <span className="hint" data-testid="wsp-runs-trial-why">{trialProblem(rows)}</span>}
        <ReadsProduction deploy={deploy} task={TRIAL_TASK} served testid="wsp-runs-trial-reads-production" />
        {production && (
          <div className="hint warn" style={{ flexBasis: '100%' }} data-testid="wsp-runs-trial-production">
            {production} is a production channel: the trial writes into the tables its connections are bound to there. A mapping whose load writer reloads (the default) replaces the target table's rows with the rows the trial reads.
          </div>
        )}
      </>}
    </div>
  )
}

/**
 * The Runs tab of a Build or Sync project's workspace (plan 33 SC20o, SC22l): the runs of what this draft published, in the project's page. The version a build of this draft last sent to a Runner names the package and the channel; each of its tasks
 * runs now from here as the channel serves it (a replication's drain, a refresh), for the signed-in person with the logins bound on the Runner, and a replication's bulk load is asked as a person thinks of it (the default segmenting, the whole
 * table or a column's range in buckets), which the drain divides against the source. The run comes back here with what it did; its log, the schedule, pause and resume, cancel and the history are the Runner's screens, linked from here (and
 * the Runner's screens link back to this workspace from the version's note). The version is the console's newest deploy of a build of this draft to a Runner, and every run, read and test goes through the console as the signed-in
 * person (Design: docs/publishing.md#runs-of-a-deployed-build): the Workspace server holds no login and calls no Runner.
 */
export function ProjectRunsPanel({ project, id, kind, paths }: { project: string; id: string; kind: typeof PROJECT_KIND.build | typeof PROJECT_KIND.sync; paths: readonly string[] }) {
  const published = useRunnerVersion(project, id)
  const at = published.data ?? null
  const operationsPublished = useRunnerVersion(project, id, undefined, OPERATIONS_ROUTE)
  const ops = kind === PROJECT_KIND.build ? (operationsPublished.data ?? null) : null
  const instance = at?.target ?? null
  const queries = useQueryClient()
  const [read, setRead] = useState<DryRunStatements | null>(null)
  // what the Runner warned of the run just queued, shown from then on: the run itself is waited for and may outlast the reading of it
  const [warning, setWarning] = useState<string | null>(null)
  const start = useMutation({
    mutationFn: async ({ task, inputs, operation, options }: { task: string; inputs: Record<string, string>; operation?: boolean; options?: { dryRun?: boolean; statements?: string; checkedRun?: string } }): Promise<Started> => {
      const on = operation ? ops : at
      setWarning(null)
      if (!on) throw new Error('No build of this draft is published to a Runner. Build it and publish it to a Runner (Builds tab); then its tasks run from here.')
      if (isBuildView(task) && inputs.show_values === 'true') {
        const { runId, warning: warned, run } = await askedWithValues(on.deploy, task, inputs)
        setWarning(warned ?? null)
        return { started: { run_id: runId, task, package: on.package, channel: on.channel, version: on.version, target: on.targetName, runner: on.targetName, instance: on.target, on_behalf_of: '' }, run, deploy: on.deploy, values: true }
      }
      // an operation, its dry run included, runs the version the deploy put on the Runner, so the statements a dry run reports are those its Apply runs; every other run here is of the version the channel serves
      const started = (await deployApi.run(on.deploy, task, inputs, !operation, options ?? {})).run
      setWarning(started.warning ?? null)
      const step = operation ? OPERATION_STEP : task === PREFLIGHT_TASK ? PREFLIGHT_STEP : kind === PROJECT_KIND.sync ? 'pass-record' : isBuildView(task) ? 'view-result' : task === CHECK_TASK ? CHECK_STEP : undefined
      return { started, run: await followStagedRun(() => deployApi.runOf(on.deploy, started.run_id, step)), deploy: on.deploy }
    },
    // a Re-check is the newest check of its channel now; a dry run of an operation that changes tables keeps the statements it reported (a plan's are its text) and its run, which the person approves to run it
    onSuccess: (done, { task, inputs, operation, options }) => {
      if (task === PREFLIGHT_TASK) void queries.invalidateQueries({ queryKey: ['console', 'newest-run'] })
      const statements = task === APPLY_PLAN ? inputs.plan_text : operationResultOf(done.run)?.statementText
      if (operation && options?.dryRun && done.run.outcome === SUCCEEDED && typeof statements === 'string') setRead({ deploy: done.deploy, task, inputs: dryRunKey(task, inputs), statements, run: done.started.run_id })
    },
  })
  const screens = at && instance ? runnerScreens(instance, at.package) : null
  const [tests, setTests] = useState<Record<string, { answer?: BindingTestAnswer; error?: string }>>({})
  const test = useMutation({
    mutationFn: async (connection: string): Promise<{ connection: string; answer?: BindingTestAnswer; error?: string }> => {
      if (!at) throw new Error('Nothing is published yet.')
      try { return { connection, answer: await deployApi.bindingTest(at.deploy, syncSlotOf(connection)) } }
      catch (e) { return { connection, error: e instanceof Error ? e.message : String(e) } }
    },
    onSuccess: ({ connection, ...result }) => setTests((t) => ({ ...t, [connection]: result })),
  })
  const connections = kind === PROJECT_KIND.sync ? connectionsOf(paths) : []
  const replications = replicationsOf(paths).filter((r) => !at || at.tasks.length === 0 || at.tasks.includes(syncTaskOf(r)))
  const tasks = kind === PROJECT_KIND.sync ? [] : (at?.tasks ?? []).filter((t) => !isBuildView(t) && t !== CHECK_TASK && t !== PREFLIGHT_TASK)
  const preflight = (at?.tasks ?? []).includes(PREFLIGHT_TASK)
  const trial = (at?.tasks ?? []).includes(TRIAL_TASK)
  const channels = useReleaseChannels()
  const production = at && isProduction(channels, at.channel) ? at.channel : null
  const recheck = kind !== PROJECT_KIND.sync && (at?.tasks ?? []).includes(CHECK_TASK)
  const views = kind === PROJECT_KIND.sync ? [] : (at?.tasks ?? []).filter(isBuildView)
  return (
    <div data-testid="wsp-runs">
      <div className="hint" style={{ marginBottom: 6 }}>
        {kind === PROJECT_KIND.sync
          ? 'The replications of the set this draft published, run on the Runner as its channel serves them. A replication whose target table does not exist yet refuses its first pass, naming the table: apply the setup on the Provisioning tab, then Run now. Try runs a replication once into the connections the channel binds, at most the rows you give into each table, and keeps no position: the replication\'s drain carries on where it was.'
          : 'The tasks of the package this draft published, run on the Runner as its channel serves them. The project\'s tests, the status of a connection and compare run there too, read only, with the logins bound on the Runner, and their documents come back here. Re-check evaluates the checks of the project\'s models again (all, or one) and clears a block when they pass, without a refresh. Build\'s operations (apply a plan, acknowledge, sample data, seeds) are tasks of the operations package, deployed with it to the same channel.'}
      </div>
      {published.isLoading ? null : at
        ? (
          <div className="hint" data-testid="wsp-runs-version">
            {at.package} version {at.version} on {at.channel} of {at.targetName} ({at.mode === 'stage' ? 'staged: its tasks run once the version is served' : 'served'}).
            {screens && <> <ConsoleLink to={screens.tasks} data-testid="wsp-runs-tasks-link">Its tasks on the Runner</ConsoleLink> (schedule, pause, resume) and <ConsoleLink to={screens.runs} data-testid="wsp-runs-history-link">its runs</ConsoleLink> (history, logs, cancel).</>}
          </div>
        )
        : <div className="hint" data-testid="wsp-runs-none">No build of this draft is published to a Runner yet: build it and publish it on the Builds tab, then its runs are here.</div>}
      <ErrorBanner error={published.error ?? start.error} />
      {kind === PROJECT_KIND.sync && connections.length > 0 && (
        <div style={{ margin: '6px 0' }} data-testid="wsp-runs-connections">
          <div className="hint">Connections: Test tries, on the Runner, the login the published channel binds to each one's slot, the way a run would ({at ? 'it needs the administrator role on the Runner' : 'after publish: nothing is bound before the set is published'}).</div>
          {at && connections.map((c) => <ConnectionTestRow key={c} connection={c} busy={test.isPending} onTest={() => test.mutate(c)} answer={tests[c]?.answer} error={tests[c]?.error} />)}
        </div>
      )}
      {at && kind === PROJECT_KIND.sync && replications.length === 0 && <div className="hint" data-testid="wsp-runs-no-replication">No replication of this draft is in the published version.</div>}
      {at && kind === PROJECT_KIND.sync && replications.map((r) => <ReplicationRow key={r} replication={r} mappings={mappingsOfReplication(paths, r)} deploy={at.deploy} busy={start.isPending} onRun={(task, inputs) => start.mutate({ task, inputs })} trial={trial} production={production} />)}
      {at && tasks.map((t) => (
        <div key={t} className="grid-row" style={{ gap: 8, alignItems: 'center', flexWrap: 'wrap' }} data-testid="wsp-runs-task" data-task={t}>
          <span className="mono" style={{ minWidth: 160 }}>{t}</span>
          <button type="button" className="btn btn-sm" disabled={start.isPending} data-testid="wsp-runs-run-now" onClick={() => start.mutate({ task: t, inputs: {} })}>Run now</button>
          <ReadsProduction deploy={at.deploy} task={t} served testid="wsp-runs-reads-production" />
        </div>
      ))}
      {at && views.length > 0 && <div className="hint" style={{ marginTop: 6 }}>Views, read only:</div>}
      {at && views.map((v) => <BuildViewRow key={v} view={v} connections={buildConnectionsOf(paths)} deploy={at.deploy} busy={start.isPending} onRun={(inputs) => start.mutate({ task: v, inputs })} />)}
      {at && recheck && <CheckRow deploy={at.deploy} busy={start.isPending} onRun={(inputs) => start.mutate({ task: CHECK_TASK, inputs })} />}
      {at && preflight && <PreflightRow deploy={at.deploy} busy={start.isPending} onRun={() => start.mutate({ task: PREFLIGHT_TASK, inputs: {} })} />}
      {at && preflight && <NewestChecks project={project} id={id} />}
      {ops && (
        <div style={{ marginTop: 6 }} data-testid="wsp-runs-operations">
          <div className="hint">Operations, from {ops.package} version {ops.version} on {ops.channel}: each writes to the database the channel binds. Dry run says what it would do and changes nothing. Dry run and Apply (or Run) both run this version, also while the channel serves another one.</div>
          {BUILD_OPERATIONS.filter((t) => ops.tasks.length === 0 || ops.tasks.includes(t)).map((t) => (
            <OperationRow key={t} task={t} connections={buildConnectionsOf(paths)} deploy={ops.deploy} busy={start.isPending} read={read}
              refused={start.variables?.operation && start.variables.task === t ? refusedConsumersOf(start.error) : []} onRun={(inputs, options) => start.mutate({ task: t, inputs, operation: true, options })} />
          ))}
        </div>
      )}
      {start.isPending && <div className="hint" data-testid="wsp-runs-running">Running on the Runner...</div>}
      {warning && <RunnerWarning text={warning} testid="wsp-runs-warning" />}
      {start.data && <RunLine result={start.data} instance={start.data.started.instance ?? instance} />}
    </div>
  )
}
