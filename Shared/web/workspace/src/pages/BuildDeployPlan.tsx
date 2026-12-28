import { useState } from 'react'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { ApiError, ErrorBanner } from '@dbdatakit/shell'
import { workspaceApi } from '../api'
import { awaitedAnswer } from '../authoringReads'
import { OPERATIONS_ROUTE, useRunnerVersion, type RunnerVersion } from '../deploys'
import { answersPath, DEPLOY_PLAN, isAnswered, optionOf, withAnswers, type Choice, type DeployPlanAnswer, type Question } from '../deployPlan'
import { filesKey } from '../draft'
import { buildConnectionsOf } from './ProjectRunsPanel'
import { ReadsProduction, RunnerWarning } from './ProductionReadWarning'

const EMPTY: Choice = { option: '', value: '', note: '' }

/**
 * The questions a plan asks, each with its options, what each does and the tool's proposal. Nothing is chosen for the person: no option is checked until they click it (or "Choose that" on the proposal), and the answers
 * are saved only when every question has one. Drawn without a query so a test can render it.
 */
export function QuestionsForm({ questions, choices, onChange, onAnswer, busy, why }: {
  questions: readonly Question[]; choices: Record<string, Choice>; onChange: (choices: Record<string, Choice>) => void; onAnswer: () => void; busy: boolean; why: string | null
}) {
  const set = (id: string, change: Partial<Choice>) => onChange({ ...choices, [id]: { ...(choices[id] ?? EMPTY), ...change } })
  const open = questions.filter((q) => !isAnswered(q, choices[q.id])).length
  return (
    <div data-testid="wsp-plan-questions">
      <div style={{ margin: '8px 0' }}>{questions.length} question{questions.length === 1 ? '' : 's'} to answer before a plan can be made. Each one is yours to decide: nothing is chosen for you.</div>
      {questions.map((q) => {
        const chosen = choices[q.id]
        const option = optionOf(q, chosen?.option)
        return (
          <fieldset key={q.id} data-testid="wsp-plan-question" data-id={q.id} style={{ marginBottom: 10 }}>
            <legend className="mono">{q.id}</legend>
            <div>{q.prompt}</div>
            {q.context.map((c, i) => <div key={i} className="hint">{c}</div>)}
            {q.options.map((o) => (
              <label key={o.key} style={{ display: 'block' }}>
                <input type="radio" name={q.id} checked={chosen?.option === o.key} onChange={() => set(q.id, { option: o.key })} data-testid={`wsp-plan-option-${o.key}`} />{' '}
                <span className="mono">{o.key}</span>: {o.description}
                {o.consequence && <span className="hint"> {o.consequence}</span>}
              </label>
            ))}
            {option?.takes_value && <input className="input mono" aria-label={`Value for ${q.id}`} placeholder={option.value_hint ?? 'value'} value={chosen?.value ?? ''} onChange={(e) => set(q.id, { value: e.target.value })} data-testid="wsp-plan-value" />}
            <input className="input" aria-label={`Note for ${q.id}`} placeholder="note (optional, kept with the answer)" value={chosen?.note ?? ''} onChange={(e) => set(q.id, { note: e.target.value })} data-testid="wsp-plan-note" />
            {q.proposal && (
              <div className="hint" data-testid="wsp-plan-proposal">
                The tool suggests <span className="mono">{q.proposal.option}{q.proposal.value ? ` = ${q.proposal.value}` : ''}</span> ({q.proposal.certainty}): {q.proposal.evidence.join('; ')}{' '}
                <button type="button" className="btn btn-sm" data-testid="wsp-plan-take-proposal" onClick={() => set(q.id, { option: q.proposal!.option, value: q.proposal!.value ?? '' })}>Choose that</button>
              </div>
            )}
          </fieldset>
        )
      })}
      <button type="button" className="btn btn-primary" disabled={busy || why !== null || open > 0} onClick={onAnswer} data-testid="wsp-plan-answer">{busy ? 'Planning...' : 'Save the answers and plan again'}</button>
      {why && <span className="hint" data-testid="wsp-plan-why"> {why}</span>}
      {!why && open > 0 && <span className="hint"> {open} without an answer.</span>}
    </div>
  )
}

/** What the plan run answered when no question is open: the plan's steps and text, or why there is none. */
export function PlanResult({ answer }: { answer: DeployPlanAnswer }) {
  const data = answer.document.data ?? {}
  const findings = answer.document.diagnostics ?? []
  return (
    <div data-testid="wsp-plan-result">
      {findings.map((f, i) => (
        <div key={i} className={f.severity === 'error' ? 'error' : 'hint'} data-testid="wsp-plan-finding">
          <span className="mono">{f.code}</span> {f.title}: {f.found}{f.fix ? ` ${f.fix}` : ''}
        </div>
      ))}
      {!data.plan && findings.every((f) => f.severity !== 'error') && (answer.document.messages ?? []).filter((m) => m.trim() !== '').map((m, i) => <div key={i} data-testid="wsp-plan-message">{m}</div>)}
      {data.plan && (
        <>
          <div style={{ margin: '8px 0' }}>Plan <span className="mono" data-testid="wsp-plan-id">{data.plan.id}</span>: {data.plan.steps.length} step{data.plan.steps.length === 1 ? '' : 's'}.</div>
          {data.plan.steps.map((s) => (
            <div key={s.id} className="grid-row" style={{ gap: 10 }} data-testid="wsp-plan-step">
              <span className="mono">{s.type}</span><span className="mono">{s.object}</span><span>{s.description}</span>
              <span className={s.risk === 'safe' ? 'hint' : 'error'}>{s.risk}</span>
            </div>
          ))}
          {answer.plan_text && (
            <details style={{ marginTop: 6 }}>
              <summary>The plan's text</summary>
              <pre className="mono" data-testid="wsp-plan-text">{answer.plan_text}</pre>
            </details>
          )}
          <div className="hint">To apply it, run <span className="mono">apply_plan</span> on the Runs tab with this id and the plan's text.</div>
        </>
      )}
      {(data.blocked?.length ?? 0) + (data.skipped?.length ?? 0) > 0 && <div className="error">Not planned: {data.blocked?.length ?? 0} blocked, {data.skipped?.length ?? 0} skipped.</div>}
    </div>
  )
}

/**
 * The deploy plan of a Build project: made on the Runner, from the version of this draft that was deployed there, against the target its channel binds to the connection's slot. The questions it asks are answered here; the answers
 * are written to `answers/<connection>.yml` of the draft and the plan is made again with them.
 */
export function BuildDeployPlan({ project, id, paths, canWrite }: { project: string; id: string; paths: readonly string[]; canWrite: boolean }) {
  const connections = buildConnectionsOf(paths)
  const [picked, setPicked] = useState('')
  const connection = connections.includes(picked) ? picked : connections[0] ?? ''
  const published = useRunnerVersion(project, id, undefined, OPERATIONS_ROUTE)
  const at = published.data ?? null
  const [choices, setChoices] = useState<Record<string, Choice>>({})
  const client = useQueryClient()
  const kept = answersPath(connection)
  // what the Runner warned of when it queued the plan's run, shown from then on
  const [warning, setWarning] = useState<string | null>(null)

  const answersText = async () => workspaceApi.readFile(project, id, kept).catch((e: unknown) => {
    if (e instanceof ApiError && e.status === 404) return ''
    throw e
  })

  const plan = useMutation({
    mutationFn: async (on: RunnerVersion): Promise<DeployPlanAnswer> => {
      setWarning(null)
      const answers = await answersText()
      const done = await awaitedAnswer<DeployPlanAnswer>(on.deploy, DEPLOY_PLAN, answers ? { connection, answers } : { connection }, undefined, { onQueued: setWarning })
      if (done.state !== 'done' || !done.answer) throw new Error(done.error ?? 'The run\'s answer is gone. Make the plan again.')
      return done.answer
    },
  })
  const questions = plan.data?.document.data?.open_questions ?? []
  const answer = useMutation({
    mutationFn: async (on: RunnerVersion) => {
      await workspaceApi.writeFile(project, id, kept, withAnswers(await answersText(), questions, choices))
      await client.invalidateQueries({ queryKey: filesKey(project, id) })
      await client.invalidateQueries({ queryKey: ['workspace', 'changes', project, id] })
      return plan.mutateAsync(on)
    },
  })
  const forget = useMutation({
    mutationFn: async () => {
      await workspaceApi.deleteFile(project, id, kept)
      await client.invalidateQueries({ queryKey: filesKey(project, id) })
    },
    onSuccess: () => { setChoices({}); setWarning(null); plan.reset(); answer.reset() },
  })
  const busy = plan.isPending || answer.isPending
  const usable = at !== null && at.tasks.includes(DEPLOY_PLAN)

  return (
    <div data-testid="wsp-deploy-plan">
      <div className="row" style={{ gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>
        {connections.length > 1 && (
          <select className="input" aria-label="Connection" value={connection} onChange={(e) => { setPicked(e.target.value); setChoices({}); setWarning(null); plan.reset(); answer.reset() }} data-testid="wsp-plan-connection">
            {connections.map((c) => <option key={c}>{c}</option>)}
          </select>
        )}
        <button type="button" className="btn" disabled={!usable || !connection || busy} onClick={() => plan.mutate(at!)} data-testid="wsp-plan-make">{busy ? 'Planning...' : 'Make a plan'}</button>
        {usable && <span className="hint">From version {at.version} of {at.package} on {at.targetName}, channel {at.channel}: the target is what the channel binds to <span className="mono">{connection}</span>. Change a model and publish a new build to plan it.</span>}
        {published.data === null && <span className="hint" data-testid="wsp-plan-unpublished">A plan is made on a Runner: build this draft and publish the build to a Runner (Builds tab).</span>}
        {at && !usable && <span className="hint" data-testid="wsp-plan-unpublished">The version on {at.targetName} has no plan task. Build this draft again and publish it.</span>}
        {paths.includes(kept) && <button type="button" className="btn-link" disabled={!canWrite || forget.isPending} onClick={() => forget.mutate()} data-testid="wsp-plan-forget">Delete the kept answers ({kept})</button>}
      </div>
      {usable && <ReadsProduction deploy={at.deploy} task={DEPLOY_PLAN} testid="wsp-plan-reads-production" />}
      {warning && <RunnerWarning text={warning} testid="wsp-plan-warning" />}
      <ErrorBanner error={published.error ?? plan.error ?? answer.error ?? forget.error} />
      {plan.data && !busy && (questions.length > 0
        ? <QuestionsForm questions={questions} choices={choices} onChange={setChoices} busy={busy} why={canWrite ? null : 'You cannot change this draft, so the answers cannot be saved.'} onAnswer={() => answer.mutate(at!)} />
        : <PlanResult answer={plan.data} />)}
    </div>
  )
}
