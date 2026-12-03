import { isValidElement, type ReactElement, type ReactNode } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it, vi } from 'vitest'
import { changeWord, commitAuthor, type ConfigCommit } from '../configHistory'
import { ConfigHistoryView, type ConfigHistoryViewProps } from './ConfigHistoryPage'

const commit = (over: Partial<ConfigCommit> = {}): ConfigCommit => ({ sha: 'a1b2c3d4e5f6', message: "Change the connection 'crm'", author: 'Ana', authorId: 'u1', at: '2026-12-03T10:00:00Z', ...over })
const props = (over: Partial<ConfigHistoryViewProps> = {}): ConfigHistoryViewProps => ({
  commits: [commit(), commit({ sha: 'f6e5d4c3b2a1', message: "Remove the connection 'old': its file was deleted on the machine", author: 'the console', authorId: 'console' })],
  uncommitted: [], open: null, diff: null, path: '', note: '', busy: false, error: null,
  onPath: () => {}, onNote: () => {}, onOpen: () => {}, onCommitUncommitted: () => {}, onUndo: () => {}, ...over,
})
const html = (over?: Partial<ConfigHistoryViewProps>) => renderToStaticMarkup(ConfigHistoryView(props(over)))

/** The element with this test id, found by expanding the view's own (hook-free) components, so a test can press a button without a browser. */
function find(node: ReactNode, testId: string): ReactElement<Record<string, unknown>> | undefined {
  if (Array.isArray(node)) { for (const child of node) { const found = find(child, testId); if (found) return found } return undefined }
  if (!isValidElement(node)) return undefined
  const element = node as ReactElement<Record<string, unknown>>
  if (element.props['data-testid'] === testId) return element
  if (typeof element.type === 'function') return find((element.type as (p: unknown) => ReactNode)(element.props), testId)
  return find(element.props.children as ReactNode, testId)
}

const opened = { sha: 'a1b2c3d4e5f6', message: "Change the connection 'crm'", truncated: false, changes: [{ path: 'connections/crm.yml', kind: 'modified', before: 'endpoint: /v1\n', after: 'endpoint: /v2\n' }] }

describe('the configuration history', () => {
  it('lists each commit with its message and author, the console\'s own as the console', () => {
    const text = html()
    expect(text).toContain("Change the connection &#x27;crm&#x27;")
    expect(text).toContain('Ana')
    expect(text).toContain('The console')
    expect(text).toContain('a1b2c3d')
    expect(text).not.toContain('data-testid="config-uncommitted"')
  })

  it('shows what an opened commit changed and undoes it', () => {
    const onUndo = vi.fn()
    const view = ConfigHistoryView(props({ open: opened.sha, diff: opened, onUndo }))
    const text = renderToStaticMarkup(view)
    expect(text).toContain('connections/crm.yml')
    expect(text).toContain('endpoint: /v1')
    expect(text).toContain('endpoint: /v2')
    const undo = find(view, 'config-commit-undo')!
    expect(undo.props.disabled).toBe(false)
    ;(undo.props.onClick as () => void)()
    expect(onUndo).toHaveBeenCalledWith(opened.sha)
  })

  it('lists the files changed on the machine, commits them, and offers no undo until they are committed', () => {
    const onCommitUncommitted = vi.fn()
    const view = ConfigHistoryView(props({ open: opened.sha, diff: opened, uncommitted: [{ path: 'bindings.yml', kind: 'modified' }], onCommitUncommitted }))
    expect(renderToStaticMarkup(view)).toContain('bindings.yml')
    expect(find(view, 'config-commit-undo')!.props.disabled).toBe(true)
    ;(find(view, 'config-uncommitted-commit')!.props.onClick as () => void)()
    expect(onCommitUncommitted).toHaveBeenCalled()
  })

  it('says when no commit touched the path asked for', () => {
    expect(html({ commits: [], path: 'connections/none.yml' })).toContain('No change touched this path.')
  })

  it('says the kinds of change and the author in words', () => {
    expect(['added', 'Modified', 'deleted', 'renamed'].map(changeWord)).toEqual(['added', 'changed', 'deleted', 'renamed'])
    expect(commitAuthor(commit({ authorId: 'console', author: 'the console' }))).toBe('The console')
  })
})
