import { useState } from 'react'
import { useMutation } from '@tanstack/react-query'
import { ErrorBanner, SUCCEEDED } from '@dbdatakit/shell'
import { workspaceApi, type CheckDiagnostic, type ProvisioningPlan, type ProvisioningSide, type StagedRun, type ToolAnswer } from '../api'
import { PROVISION_TASK, useProvisioningApply, type ProvisioningStatements } from '../designerData'
import { useDraftOrNull } from '../draft'
import { unsavedOf } from '../unsaved'
import { replicationsOf } from '../syncSchemas'
import type { SourceSettings } from '../authoringReads'
import { SourceSettingsRead } from './SourceSettingsRead'
import { ReadsProduction, RunnerWarning } from './ProductionReadWarning'

export { AppliedStep, followStagedRun } from '../designerData'


interface ReportStep { title?: string; succeeded?: boolean; error?: string | null }
/** The statements a run of `provision` reports, each with whether it ran (the run's `provision-applied` step). */
export const reportedSteps = (run: StagedRun): ReportStep[] =>
  (run.steps ?? []).flatMap((s) => ((s.result as { steps?: ReportStep[] } | null)?.steps ?? []))

export function RunResult({ run }: { run: StagedRun }) {
  return (
    <div className="card flush" style={{ marginTop: 8, padding: '6px 10px' }} data-testid="wsp-prov-run-result" data-outcome={run.outcome}>
      <div>Run <span className="mono">{run.id}</span> of version {run.version ?? '?'}: <span className={run.outcome === SUCCEEDED ? '' : 'error'}>{run.finished ? run.outcome : `${run.outcome}, not ended yet; follow it on the Runner`}</span></div>
      {run.failure && <div className="error" data-testid="wsp-prov-run-failure">{run.failure.message}</div>}
      {reportedSteps(run).map((s, i) => <div key={i} className={s.succeeded ? 'hint' : 'error'} data-testid="wsp-prov-run-step">{s.succeeded ? 'Done' : 'Failed'}: {s.title}{s.error ? ` (${s.error})` : ''}</div>)}
    </div>
  )
}

/**
 * The statements a dry run of `provision` reported on the Runner for one mapping's side, for the person to read before they run: **Apply** waits until the person ticks that they read and approve them, and the run that follows runs
 * exactly those (the console signs them with the run). With no statements, the Runner found nothing to change and nothing is offered. `prefix` names the test ids of the screen that shows it.
 */
export function ProvisioningApproval({ read, busy, onApply, onCancel, prefix = 'wsp-prov' }: { read: ProvisioningStatements; busy: boolean; onApply: () => void; onCancel: () => void; prefix?: string }) {
  const [approved, setApproved] = useState(false)
  const nothing = read.statementText.trim() === ''
  return (
    <div className="card flush" style={{ marginTop: 8, padding: '6px 10px' }} data-testid={`${prefix}-approval`} data-mapping={read.target.mapping} data-action={read.target.action}>
      <div className="hint">The dry run on the Runner, with the read login, planned these for <span className="mono">{read.target.mapping}</span> (<span className="mono">{read.target.action}</span>). Apply runs exactly these and nothing else.</div>
      {nothing
        ? <div className="hint" data-testid={`${prefix}-nothing`}>Nothing to apply: the Runner found the database as the plan wants it.</div>
        : <pre className="mono" style={{ margin: 0, overflow: 'auto', maxHeight: 260, whiteSpace: 'pre-wrap' }} data-testid={`${prefix}-statements`}>{read.statementText}</pre>}
      <div className="row" style={{ gap: 8, alignItems: 'center', marginTop: 4, flexWrap: 'wrap' }}>
        {!nothing && <label className="hint"><input type="checkbox" checked={approved} onChange={(e) => setApproved(e.target.checked)} data-testid={`${prefix}-approve`} /> I read the statements above and approve them</label>}
        {!nothing && <button type="button" className="btn btn-primary btn-sm" disabled={busy || !approved} data-testid={`${prefix}-apply-approved`} onClick={onApply}>Apply</button>}
        <button type="button" className="btn btn-sm" disabled={busy} data-testid={`${prefix}-approval-cancel`} onClick={onCancel}>{nothing ? 'Close' : 'Cancel'}</button>
      </div>
    </div>
  )
}

const findingLine = (d: CheckDiagnostic) => `${d.file ? `${d.file}${d.line ? `:${d.line}` : ''} ` : ''}${d.code}: ${d.message}`

/** What each state says in a sentence; `unknown` is never shown as if nothing were needed. */
export const stateWord = (state: ProvisioningSide['state']): string =>
  state === 'satisfied' ? 'nothing to do' : state === 'missing' ? 'would change' : state === 'unsupported' ? 'cannot be planned' : 'not known from the cache'

type Apply = (mapping: string, action: string) => void

function Side({ label, side, mapping, onApply }: { label: string; side: ProvisioningSide | null; mapping: string; onApply?: Apply }) {
  if (!side) return null
  return (
    <div style={{ marginTop: 6 }} data-testid="wsp-prov-side" data-side={label} data-state={side.state}>
      <div><span className="hint">{label}</span> <span className="mono">{side.action}</span>: <span className={side.state === 'missing' ? '' : 'hint'} data-testid="wsp-prov-state">{stateWord(side.state)}</span></div>
      {side.steps.map((s, i) => (
        <div key={i} data-testid="wsp-prov-step">
          <div className="hint">{s.description} <span className={s.risk === 'safe' ? 'hint' : 'error'} data-testid="wsp-prov-risk">{s.risk}</span>{s.reasons.length > 0 ? ` (${s.reasons.join('; ')})` : ''}</div>
          <pre className="mono" style={{ margin: 0, overflow: 'auto', maxHeight: 220 }} data-testid="wsp-prov-sql">{s.text}</pre>
        </div>
      ))}
      {side.warnings.map((w, i) => <div key={i} className="hint" data-testid="wsp-prov-warning">{w}</div>)}
      {onApply && side.state !== 'satisfied' && side.state !== 'unsupported' && (
        <button type="button" className="btn" style={{ marginTop: 4 }} data-testid="wsp-prov-apply" onClick={() => onApply(mapping, side.action)}>Apply on the Runner</button>
      )}
    </div>
  )
}

/** The plan of a replication's tables: per mapping the source and the target side, each with its statements read as the server would run them. With `onApply`, a side that would change offers to apply it on the Runner. */
export function ProvisioningPlanView({ answer, onApply }: { answer: ToolAnswer<ProvisioningPlan>; onApply?: Apply }) {
  const plan = answer.data
  return (
    <div data-testid="wsp-prov-result" data-ok={String(answer.ok)}>
      {answer.diagnostics.map((d, i) => <div key={i} className="error" data-testid="wsp-prov-finding">{findingLine(d)}</div>)}
      {plan && (
        <>
          <div className="hint" data-testid="wsp-prov-cache">From the catalog cache made {plan.cache_generated_at ?? 'at an unknown time'}{plan.cache_server ? ` by ${plan.cache_server}` : ''}: no connection was opened.</div>
          {plan.mappings.length === 0 && <div className="hint" data-testid="wsp-prov-none">The replication has no table mapping.</div>}
          {plan.mappings.map((m) => (
            <div key={m.mapping} className="card flush" style={{ marginTop: 8, padding: '6px 10px' }} data-testid="wsp-prov-mapping" data-name={m.mapping}>
              <div className="mono">{m.mapping}{m.source && m.target ? <span className="hint"> {m.source.connection}.{m.source.table} to {m.target.connection}.{m.target.table}</span> : null}</div>
              {m.excluded && <div className="error" data-testid="wsp-prov-excluded">Not planned: {m.excluded}</div>}
              <Side label="source" side={m.source_plan} mapping={m.mapping} onApply={onApply} />
              <Side label="target" side={m.target_plan} mapping={m.mapping} onApply={onApply} />
            </div>
          ))}
        </>
      )}
    </div>
  )
}

/**
 * The Provisioning tab of a Sync project's workspace (plan 33 SC22j): what a replication needs of its two databases, planned offline from the draft's catalog cache (the target's tables and columns) and the mappings' own column caches. The statements are the product's planners'
 * (the create or alter of the target table). The cache holds no index, foreign key or default, and the source's change-capture state is the live server's, so those say so. **Apply** (plan 28c E21, step e) runs the set's manual task `provision`
 * of the version the console's newest deploy of a build of this draft put on a Runner, for the signed-in person, through the console (Design: docs/publishing.md#runs-of-a-deployed-build): first its dry run, which reports the statements,
 * then, once the person approved them, the run of exactly those. The DDL runs there under the logins bound on the Runner's channel, and the Workspace server holds none and calls no Runner.
 */
export function SyncProvisioningPanel({ project, id, paths }: { project: string; id: string; paths: readonly string[] }) {
  const replications = replicationsOf(paths)
  const [chosen, setChosen] = useState('')
  const replication = chosen !== '' && replications.includes(chosen) ? chosen : (replications[0] ?? '')
  // the plan reads the draft as the person sees it: the unsaved edits of the frame (both areas share them) go with the question, as the Designer's tabs send them
  const draft = useDraftOrNull()
  // what was read of the source connections, carried into each plan; it is kept on this screen only
  const [read, setRead] = useState<Record<string, SourceSettings>>({})
  const plan = useMutation({
    mutationFn: async ({ name, facts }: { name: string; facts: Record<string, SourceSettings> }) => {
      const unsaved = draft ? unsavedOf(draft.dirtyPaths, draft.textOf) : {}
      return { answer: await workspaceApi.provisioningPlan(project, id, name, unsaved, undefined, facts), included: Object.keys(unsaved).length }
    },
  })
  const unread = [...new Set((plan.data?.answer.data?.mappings ?? []).filter((m) => m.source_plan?.state === 'unknown').flatMap((m) => m.source ? [m.source.connection] : []))]
  const settingsRead = (connection: string, settings: SourceSettings) => {
    const facts = { ...read, [connection]: settings }
    setRead(facts)
    plan.mutate({ name: replication, facts })
  }
  // the version the console's newest deploy of a build of this draft put on a Runner, and the task provision of it: its dry run reads the statements, the person approves them, the run applies them
  const { staged, read: dryRun, apply, warning } = useProvisioningApply(project, id)
  const busy = dryRun.isPending || apply.isPending
  const asked = dryRun.data && !(apply.isSuccess && apply.variables === dryRun.data) ? dryRun.data : null
  return (
    <div data-testid="wsp-prov">
      <div className="hint" style={{ marginBottom: 6 }}>The plan of a replication's tables, made offline from the catalog cache of this draft and its unsaved edits. Applying it runs DDL on a Runner, as the task provision of the version a build of this draft staged there.</div>
      <div className="hint" data-testid="wsp-prov-staged">{staged.data ? `${staged.data.mode === 'serve' ? 'Published' : 'Staged'}: ${staged.data.package} version ${staged.data.version} on ${staged.data.channel} of ${staged.data.targetName}.` : staged.isLoading ? '' : 'No build of this draft is staged on a Runner yet, so nothing can be applied.'}</div>
      <ReadsProduction deploy={staged.data?.deploy} task={PROVISION_TASK} testid="wsp-prov-reads-production" />
      {replications.length === 0
        ? <div className="hint" data-testid="wsp-prov-no-replication">No replication yet.</div>
        : (
          <div className="row" style={{ gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>
            <select className="input mono" aria-label="Replication" value={replication} onChange={(e) => setChosen(e.target.value)} data-testid="wsp-prov-replication">
              {replications.map((r) => <option key={r} value={r}>{r}</option>)}
            </select>
            <button type="button" className="btn btn-primary" disabled={plan.isPending} data-testid="wsp-prov-run" onClick={() => plan.mutate({ name: replication, facts: read })}>{plan.isPending ? 'Planning...' : 'Plan from the catalog cache'}</button>
          </div>
        )}
      <ErrorBanner error={plan.error} />
      {plan.data && <div className="hint" data-testid="wsp-prov-basis" data-unsaved={plan.data.included}>{plan.data.included === 0 ? 'Planned from the saved files.' : `Planned with ${plan.data.included === 1 ? 'its one unsaved edit' : `its ${plan.data.included} unsaved edits`} included. Apply runs the version on the Runner, so a statement that comes from an unsaved edit is applied only after the edit is saved, built and published.`}</div>}
      {plan.data && <ProvisioningPlanView answer={plan.data.answer} onApply={staged.data && !busy ? (mapping, action) => { apply.reset(); dryRun.mutate({ replication, mapping, action }) } : undefined} />}
      {[...new Set([...unread, ...Object.keys(read)])].map((connection) => <SourceSettingsRead key={connection} project={project} connection={connection} onRead={settingsRead} />)}
      {dryRun.isPending && <div className="hint" data-testid="wsp-prov-reading">Reading the statements on the Runner (a dry run)...</div>}
      {asked && <ProvisioningApproval key={`${asked.target.mapping}/${asked.target.action}/${asked.statementText}`} read={asked} busy={busy} onApply={() => apply.mutate(asked)} onCancel={() => dryRun.reset()} />}
      {apply.isPending && <div className="hint" data-testid="wsp-prov-applying">Applying on the Runner...</div>}
      {warning && <RunnerWarning text={warning} testid="wsp-prov-warning-run" />}
      <ErrorBanner error={dryRun.error ?? apply.error} />
      {apply.data && <RunResult run={apply.data} />}
    </div>
  )
}
