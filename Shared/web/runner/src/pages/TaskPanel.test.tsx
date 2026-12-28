import { isValidElement, type ReactElement, type ReactNode } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { ApiError } from '@dbdatakit/shell'
import type { TaskSchedule, TaskStatus } from '../api'
import { TaskPanelView, type TaskPanelViewProps } from './TaskPanel'

const task: TaskStatus = { package: 'sales', channel: 'prod', task: 'refresh-sqlserver-hourly', version: 3, next_due: null, last_run: null, running: 0, queued: 0, next_attempt_at: null, paused: false, paused_by: null, problem: null, required_labels: [], waiting_reason: null }
const schedule = (over: Partial<TaskSchedule> = {}): TaskSchedule => ({ task: 'sales/prod/refresh-sqlserver-hourly', handled_up_to: null, paused: false, paused_by: null, paused_at: null, running: 0, queued: 0, version: 3, recording_warning: null, ...over })

function props(over: Partial<TaskPanelViewProps> = {}): TaskPanelViewProps {
  return { task, canAct: true, schedule: schedule(), scheduleLoading: false, scheduleError: null, inputsText: '', busy: false, queued: null, failure: null, onInputs: () => {}, onRun: () => {}, recordHttp: false, onRecordHttp: () => {}, ...over }
}
const html = (over?: Partial<TaskPanelViewProps>) => renderToStaticMarkup(TaskPanelView(props(over)))

function find(node: ReactNode, testId: string): ReactElement<Record<string, unknown>> | undefined {
  if (Array.isArray(node)) { for (const child of node) { const found = find(child, testId); if (found) return found } return undefined }
  if (!isValidElement(node)) return undefined
  const element = node as ReactElement<Record<string, unknown>>
  if (element.props['data-testid'] === testId) return element
  if (typeof element.type === 'function') return find((element.type as (p: unknown) => ReactNode)(element.props), testId)
  return find(element.props.children as ReactNode, testId)
}
const prop = (over: Partial<TaskPanelViewProps>, id: string, name: string) => find(TaskPanelView(props(over)), id)!.props[name]

describe('the task panel', () => {
  it('offers no run for a task that creates, alters or drops tables', () => {
    expect(html()).toContain('runner-task-run-with-inputs')
    expect(html({ task: { ...task, ddl: true } })).not.toContain('runner-task-run-inputs')
  })
  it('says where the schedule stands: its position, its pause and what is in flight', () => {
    expect(html()).toContain('No position yet')
    const text = html({ schedule: schedule({ handled_up_to: '2026-11-08T10:00:00Z', paused: true, paused_by: 'bob', running: 1, queued: 2 }) })
    expect(text).toContain('Paused by bob.')
    expect(text).toContain('1 running, 2 waiting.')
  })
  it('shows loading while the schedule is on its way', () => {
    const loading = html({ schedule: undefined, scheduleLoading: true })
    expect(loading).toContain('runner-task-panel-loading')
    expect(loading).not.toContain('runner-task-schedule')
  })
  it('shows a schedule that could not be read in the banner', () => {
    expect(html({ schedule: undefined, scheduleError: new ApiError(404, 'The runner has no such task', null) })).toContain('The runner has no such task')
  })
  it('offers nothing to a person without the operator role, and says so', () => {
    const view = props({ canAct: false })
    expect(find(TaskPanelView(view), 'runner-task-run-with-inputs')!.props.disabled).toBe(true)
    expect(renderToStaticMarkup(TaskPanelView(view))).toContain('needs the operator role')
  })
  it('runs with the inputs it was given, and names a line that is not one before anything is sent', () => {
    const sent: unknown[] = []
    ;(prop({ inputsText: 'since=2026-01-01\nlimit=5', onRun: (i) => sent.push(i) }, 'runner-task-run-with-inputs', 'onClick') as () => void)()
    expect(sent).toEqual([{ since: '2026-01-01', limit: '5' }])
    expect(prop({ inputsText: 'oops' }, 'runner-task-run-with-inputs', 'disabled')).toBe(true)
    expect(html({ inputsText: 'oops' })).toContain('&quot;oops&quot; is not name=value.')
  })
  it('warns above the run button when a read slot the channel leaves unbound reads production, naming the channel, the slot and the connection', () => {
    const test = { ...task, channel: 'test' }
    expect(html({ task: test })).not.toContain('runner-task-reads-production')
    const warning = "sales/test/refresh-sqlserver-hourly reads production's data: the slot 'source' has no binding in 'test', so it reads the connection 'erp' that the production channel 'prod' binds it to."
    const text = html({ task: test, schedule: schedule({ production_read_warning: warning }) })
    expect(text).toContain('runner-task-reads-production')
    expect(text).toContain('the slot &#x27;source&#x27; has no binding in &#x27;test&#x27;')
    expect(text.indexOf('runner-task-reads-production')).toBeLessThan(text.indexOf('runner-task-run-with-inputs'))
  })
  it('offers to record a run in every channel, and shows the warning the Runner gives before a recorded run in production starts', () => {
    const turned: boolean[] = []
    const dev = { ...task, channel: 'dev' }
    const warned = schedule({ recording_warning: "sales/prod/refresh-sqlserver-hourly runs in the production channel 'prod' with recording on: it may hold customer data." })
    expect(prop({ task: dev }, 'runner-task-record-http', 'disabled')).toBe(false)
    ;(prop({ task: dev, onRecordHttp: (on) => turned.push(on) }, 'runner-task-record-http', 'onChange') as (e: { target: { checked: boolean } }) => void)({ target: { checked: true } })
    expect(turned).toEqual([true])
    expect(prop({ task, recordHttp: true }, 'runner-task-record-http', 'disabled')).toBe(false)
    expect(prop({ task, recordHttp: true }, 'runner-task-record-http', 'checked')).toBe(true)
    expect(html({ task, schedule: warned, recordHttp: true })).toContain('runner-task-record-http-production')
    expect(html({ task, schedule: warned, recordHttp: true })).toContain('with recording on: it may hold customer data.')
    expect(html({ task, schedule: warned, recordHttp: false })).not.toContain('runner-task-record-http-production')
    // a task outside production: the Runner gives no warning, and the panel shows none
    expect(html({ task: dev, recordHttp: true })).not.toContain('runner-task-record-http-production')
    // before the schedule is read, the panel has no warning to show
    expect(html({ task, schedule: undefined, recordHttp: true })).not.toContain('runner-task-record-http-production')
    expect(prop({ task, recordHttp: true }, 'runner-task-run-with-inputs', 'disabled')).toBe(false)
  })
  it('shows a refusal in the server\'s words and the run that was queued', () => {
    expect(html({ failure: new ApiError(403, 'This needs the operator role.', null) })).toContain('This needs the operator role.')
    expect(html({ queued: 'Run 42 queued.' })).toContain('runner-task-run-queued')
  })
})
