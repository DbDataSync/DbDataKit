import { useState } from 'react'
import { Link as ConsoleLink } from 'react-router-dom'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ErrorBanner } from '@dbdatakit/shell'
import { runnerApi, type TaskSchedule, type TaskStatus } from '../api'
import { parseInputs } from '../inputs'
import { taskKey } from '../model'
import { CheckpointsCard } from './CheckpointsCard'
import { DeadLettersCard } from './DeadLettersCard'
import { InDoubtCard } from './InDoubtCard'
import { when } from './format'
import { workspaceOriginOf, workspaceRunsLink } from '../origin'

export interface TaskPanelViewProps {
  task: TaskStatus
  /** Whether the person is offered the controls: the runner's operator role, which the server checks again. */
  canAct: boolean
  schedule: TaskSchedule | undefined
  scheduleLoading: boolean
  /** Why the schedule could not be read, if it could not. */
  scheduleError: unknown
  inputsText: string
  busy: boolean
  /** The last run queued, shown until the next try. */
  queued: string | null
  /** The last call that was refused or failed. */
  failure: unknown
  onInputs: (text: string) => void
  onRun: (inputs: Record<string, string>) => void
  /** Whether the next run records its HTTP exchanges, for its page to add to a draft's tests. When it does, the panel shows the warning the schedule read carries (production only). */
  recordHttp: boolean
  onRecordHttp: (on: boolean) => void
}

/** The task's details without their calls: where its schedule stands, and run now with inputs. Hook-free so a test can draw it and press its buttons. */
export function TaskPanelView(p: TaskPanelViewProps) {
  const parsed = parseInputs(p.inputsText)
  return (
    <div style={{ gridColumn: '1 / -1', whiteSpace: 'normal' }} className="card" data-testid="runner-task-panel" data-task={taskKey(p.task)}>
      <div className="card-body">
        <ErrorBanner error={p.scheduleError ?? p.failure} />
        {p.scheduleLoading && <div className="empty" data-testid="runner-task-panel-loading">Loading…</div>}
        {p.schedule && (
          <div data-testid="runner-task-schedule">
            <div className="hint" data-testid="runner-task-position">
              {p.schedule.handled_up_to ? `Scheduled times up to ${when(p.schedule.handled_up_to)} are dealt with.` : 'No position yet: the first scheduled time has not been seen.'}
              {p.schedule.paused && ` Paused${p.schedule.paused_by ? ` by ${p.schedule.paused_by}` : ''}.`} {p.schedule.running} running, {p.schedule.queued} waiting.
            </div>
          </div>
        )}

        {!p.task.ddl && <div style={{ marginTop: 14 }} data-testid="runner-task-run-inputs">
          <label style={{ display: 'block' }}>
            <span className="hint">Run now with inputs, one <span className="mono">name=value</span> per line (empty: the task&apos;s defaults)</span>
            <textarea className="input mono" rows={2} value={p.inputsText} onChange={(e) => p.onInputs(e.target.value)} disabled={!p.canAct} data-testid="runner-task-inputs" style={{ width: '100%', marginTop: 4 }} />
          </label>
          <label className="row" style={{ gap: 6, marginTop: 6 }}>
            <input type="checkbox" checked={p.recordHttp} disabled={!p.canAct} onChange={(e) => p.onRecordHttp(e.target.checked)} data-testid="runner-task-record-http" />
            <span>Record the HTTP requests and answers, for a test of the project</span>
          </label>
          {p.schedule?.production_read_warning && <div className="banner" role="alert" style={{ marginTop: 6 }} data-testid="runner-task-reads-production"><span className="mark">!</span><span>{p.schedule.production_read_warning}</span></div>}
          {p.recordHttp && p.schedule?.recording_warning && <div className="banner" role="alert" style={{ marginTop: 6 }} data-testid="runner-task-record-http-production"><span className="mark">!</span><span>{p.schedule.recording_warning}</span></div>}
          <div className="row" style={{ gap: 10, marginTop: 6 }}>
            <button type="button" className="btn" disabled={!p.canAct || parsed.problem !== null || p.busy} onClick={() => p.onRun(parsed.inputs)} data-testid="runner-task-run-with-inputs">Run now with these inputs</button>
            {parsed.problem && <span className="hint" data-testid="runner-task-inputs-why">{parsed.problem}</span>}
            {!p.canAct && <span className="hint" data-testid="runner-task-inputs-why">Running a task needs the operator role on this runner.</span>}
          </div>
          {p.queued && <div className="hint" style={{ marginTop: 4 }} data-testid="runner-task-run-queued">{p.queued}</div>}
        </div>}
      </div>
    </div>
  )
}

/** Where the task's served version was authored (plan 33 SC20o, SC22l): the Workspace project its note names, linked to that project's Runs tab, so the project and the Runner each lead to the other. Nothing when the version names none. */
export function TaskOrigin({ task }: { task: TaskStatus }) {
  const definition = useQuery({ queryKey: ['runner', 'definition', task.package], queryFn: () => runnerApi.definition(task.package), retry: false })
  const version = definition.data?.versions.find((v) => String(v.version) === String(task.version))
  const origin = workspaceOriginOf(version?.note)
  if (!origin) return null
  return (
    <div className="hint" style={{ gridColumn: '1 / -1', marginTop: 6 }} data-testid="runner-task-origin">
      Authored in the Workspace: project <span className="mono">{origin.project}</span> of workspace <span className="mono">{origin.workspace}</span>, draft <span className="mono">{origin.draft}</span> (<ConsoleLink to={workspaceRunsLink(origin)} data-testid="runner-task-origin-link">open its Runs</ConsoleLink>).
    </div>
  )
}

/** The details of one task, open under its row (plan 33, UE06): the schedule is read from the runner while it is open. */
export function TaskPanel({ task, canAct }: { task: TaskStatus; canAct: boolean }) {
  const client = useQueryClient()
  const key = { package: task.package, channel: task.channel, task: task.task }
  const schedule = useQuery({ queryKey: ['runner', 'schedule', taskKey(task)], queryFn: () => runnerApi.schedule(key), refetchInterval: 5000 })
  const [inputs, setInputs] = useState('')
  const [queued, setQueued] = useState<string | null>(null)
  const [record, setRecord] = useState(false)
  const run = useMutation({
    mutationFn: (values: Record<string, string>) => runnerApi.run(key, values, record),
    onSuccess: (answer) => { setQueued(`Run ${answer.run_id} queued.${answer.warning ? ` ${answer.warning}` : ''}`); client.invalidateQueries({ queryKey: ['runner'] }) },
  })
  return (
    <>
    <TaskOrigin task={task} />
    <TaskPanelView
      task={task} canAct={canAct} schedule={schedule.data} scheduleLoading={schedule.isLoading} scheduleError={schedule.error}
      inputsText={inputs} busy={run.isPending} queued={queued} failure={run.error}
      onInputs={(text) => { setInputs(text); run.reset() }}
      onRun={(values) => { setQueued(null); run.mutate(values) }}
      recordHttp={record} onRecordHttp={setRecord}
    />
    <InDoubtCard task={task} canAct={canAct} />
    <DeadLettersCard task={task} canAct={canAct} />
    <CheckpointsCard task={task} canAct={canAct} />
    </>
  )
}
