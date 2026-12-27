import { isValidElement, type ReactElement, type ReactNode } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it, vi } from 'vitest'
import { noLogFilter, type LogEntry } from '../logs'
import { LogsView, type LogsViewProps } from './LogsPage'

const id = '7f3a2c09d1e84b5f9a6c3e2d1b0a9f8e'
const entry = (over: Partial<LogEntry> = {}): LogEntry => ({ id: 1, at: '2026-12-24T09:00:00Z', level: 'information', category: 'DbDataRunner.Engine', event: null, message: 'A task started.', exception: null, failure: null, ...over })
const failed = entry({ id: 2, level: 'error', message: `GET /api/v1/runs failed (failure ${id})`, exception: 'Npgsql.PostgresException: 42703: column "regoin" does not exist', failure: id })
const props = (over: Partial<LogsViewProps> = {}): LogsViewProps => ({
  services: [{ id: 'console', name: 'This console', reachable: true }, { id: 'r1', name: 'runner-a', reachable: true }],
  service: 'r1', filter: noLogFilter, found: { entries: [entry(), failed], total: 2, counts: [{ key: 'information', count: 1 }, { key: 'error', count: 1 }] },
  entries: [entry(), failed], loading: false, error: null, hasMore: false, loadingMore: false, open: null,
  levels: { level: 'information', framework: ['Microsoft.', 'System.', 'Grpc.'], set: [{ category: null, level: 'debug', since: '2026-12-24T09:00:00Z', until: '2026-12-24T09:10:00Z', by: 'omar' }] },
  levelsError: null, raise: { level: 'debug', for: '10m', category: '' }, raising: false,
  lasting: { service: 'r1', file: 'servers/r1/runner.yaml', level: 'information', keepDays: 14 }, keep: { level: 'warning', keep_days: 30 }, keeping: false,
  onService: () => {}, onFilter: () => {}, onSearch: () => {}, onMore: () => {}, onOpen: () => {}, onRaise: () => {}, onSetLevel: () => {}, onClearLevel: () => {},
  onKeepChange: () => {}, onKeep: () => {},
  ...over,
})
const html = (over?: Partial<LogsViewProps>) => renderToStaticMarkup(LogsView(props(over)))

/** The element with this test id, found by expanding the view's own (hook-free) components, so a test can press a button without a browser. */
function find(node: ReactNode, testId: string): ReactElement<Record<string, unknown>> | undefined {
  if (Array.isArray(node)) { for (const child of node) { const found = find(child, testId); if (found) return found } return undefined }
  if (!isValidElement(node)) return undefined
  const element = node as ReactElement<Record<string, unknown>>
  if (element.props['data-testid'] === testId) return element
  if (typeof element.type === 'function') return find((element.type as (p: unknown) => ReactNode)(element.props), testId)
  return find(element.props.children as ReactNode, testId)
}

describe('the Logs page', () => {
  it('shows the total, the counts and each entry; an entry with an exception opens', () => {
    const text = html()
    expect(text).toContain('2 entries')
    expect(text).toContain('information: 1')
    expect(text).toContain('error: 1')
    expect(text).toContain('A task started.')
    expect(text).toContain(`data-failure="${id}"`)
    expect(text).not.toContain('column &quot;regoin&quot;')
    expect(html({ open: 2 })).toContain('column &quot;regoin&quot; does not exist')
  })

  it('shows the service\'s level and a raise with its end, which ends at once when asked', () => {
    const text = html()
    expect(text).toContain('The service writes <b>information</b> and up')
    expect(text).toContain('The whole service')
    expect(text).toContain('set by omar')
    const onClearLevel = vi.fn()
    ;(find(LogsView(props({ onClearLevel })), 'logs-level-end')!.props.onClick as () => void)()
    expect(onClearLevel).toHaveBeenCalledWith(null)
  })

  it('sets the level asked for, and searches when the form is sent', () => {
    const onSetLevel = vi.fn()
    ;(find(LogsView(props({ onSetLevel })), 'logs-set-go')!.props.onClick as () => void)()
    expect(onSetLevel).toHaveBeenCalled()
    const onSearch = vi.fn()
    ;(find(LogsView(props({ onSearch })), 'logs-filter')!.props.onSubmit as (e: { preventDefault: () => void }) => void)({ preventDefault: () => {} })
    expect(onSearch).toHaveBeenCalled()
  })

  it('shows the lasting level and the file that keeps it, and keeps the level and days asked for', () => {
    const text = html()
    expect(text).toContain('keeps <b>information</b> and up for <b>14</b> days, in <span class="mono">servers/r1/runner.yaml</span>')
    expect(text).not.toContain('takes it when its copy')
    expect(html({ levels: { level: 'warning', framework: [], set: [] } })).toContain('The service takes it when its copy of its configuration arrives.')
    const onKeepChange = vi.fn()
    ;(find(LogsView(props({ onKeepChange })), 'logs-keep-days')!.props.onChange as (e: { target: { value: string } }) => void)({ target: { value: '60' } })
    expect(onKeepChange).toHaveBeenCalledWith({ level: 'warning', keep_days: 60 })
    const onKeep = vi.fn()
    ;(find(LogsView(props({ onKeep })), 'logs-keep-go')!.props.onClick as () => void)()
    expect(onKeep).toHaveBeenCalled()
  })

  it('says when nothing matches, and names a server that does not answer', () => {
    expect(html({ found: { entries: [], total: 0, counts: [] }, entries: [] })).toContain('No entry matches the search.')
    expect(html({ services: [{ id: 'r1', name: 'runner-a', reachable: false }] })).toContain('runner-a is not answering')
  })
})
