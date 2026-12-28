import { isValidElement, type ReactElement, type ReactNode } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it, vi } from 'vitest'
import { changeWord, commitAuthor, copyState, instancesState, type ConfigCommit, type ServerConfigCopy } from '../configHistory'
import { ConfigHistoryView, type ConfigHistoryViewProps } from './ConfigHistoryPage'

const commit = (over: Partial<ConfigCommit> = {}): ConfigCommit => ({ sha: 'a1b2c3d4e5f6', message: "Change the connection 'crm'", author: 'Ana', authorId: 'u1', at: '2026-12-03T10:00:00Z', ...over })
const props = (over: Partial<ConfigHistoryViewProps> = {}): ConfigHistoryViewProps => ({
  commits: [commit(), commit({ sha: 'f6e5d4c3b2a1', message: "Remove the connection 'old': its file was deleted on the machine", author: 'the console', authorId: 'console' })],
  uncommitted: [], servers: [], open: null, diff: null, path: '', note: '', busy: false, error: null,
  onPath: () => {}, onNote: () => {}, onOpen: () => {}, onCommitUncommitted: () => {}, onUndo: () => {}, onSend: () => {}, onResolve: () => {}, ...over,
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

const server = (over: Partial<ServerConfigCopy> = {}): ServerConfigCopy => ({
  server: 'r1', name: 'runners-eu', folder: 'servers/r1/', expected: 'b2c3d4e5f6a1', held: 'a1b2c3d4e5f6', receivedAt: '2026-12-03T10:00:00Z',
  keepsCopy: true, reachable: false, behind: true, checkedAt: '2026-12-03T10:05:00Z', taken: 0, problem: 'the server did not answer', ...over,
})

describe('the servers card', () => {
  it('offers a server that keeps a copy the configuration folder of a lost server it replaces', () => {
    const onReplace = vi.fn()
    const view = ConfigHistoryView(props({ servers: [server()], onReplace }))
    const text = renderToStaticMarkup(view)
    expect(text).toContain('data-testid="config-server-replaces"')
    expect(text).toContain('Take over its configuration')
    const row = find(view, 'config-server')!
    const replace = (function within(node: ReactNode): ReactElement<Record<string, unknown>> | undefined {
      if (Array.isArray(node)) { for (const child of node) { const found = within(child); if (found) return found } return undefined }
      if (!isValidElement(node)) return undefined
      const element = node as ReactElement<Record<string, unknown>>
      if (typeof element.props.onReplace === 'function') return element
      return within(element.props.children as ReactNode)
    })(row)!
    ;(replace.props.onReplace as (from: string) => void)('lost-proxy')
    expect(onReplace).toHaveBeenCalledWith('r1', 'lost-proxy')
  })

  it('is left out when no server is joined', () => {
    expect(html()).not.toContain('data-testid="config-servers"')
  })

  it('shows a server behind with the commit it holds, opens its history and sends its configuration folder', () => {
    const onPath = vi.fn()
    const onSend = vi.fn()
    const view = ConfigHistoryView(props({ servers: [server(), server({ server: 'w1', name: 'workspace', folder: 'servers/w1/', keepsCopy: false, behind: false, held: null, expected: null, problem: null })], onPath, onSend }))
    const text = renderToStaticMarkup(view)
    expect(text).toContain('runners-eu')
    expect(text).toContain('behind, not reachable')
    expect(text).toContain('holds a1b2c3d of b2c3d4e')
    expect(text).toContain('keeps no copy')
    ;(find(view, 'config-server-history')!.props.onClick as () => void)()
    expect(onPath).toHaveBeenCalledWith('servers/r1/')
    ;(find(view, 'config-server-send')!.props.onClick as () => void)()
    expect(onSend).toHaveBeenCalledWith('r1')
  })

  it('shows a conflict loudly and keeps either side', () => {
    const onResolve = vi.fn()
    const conflict = server({ reachable: true, problem: 'runners-eu and the console both changed connections/crm.yaml since commit a1b2c3d', block: { kind: 'conflict', files: ['connections/crm.yaml'], held: 'a1b2c3d4e5f6', central: 'b2c3d4e5f6a1' } })
    const view = ConfigHistoryView(props({ servers: [conflict], onResolve }))
    const text = renderToStaticMarkup(view)
    expect(text).toContain('in conflict')
    expect(text).toContain('both changed connections/crm.yaml')
    ;(find(view, 'config-server-keep-server')!.props.onClick as () => void)()
    expect(onResolve).toHaveBeenCalledWith('r1', 'server')
    ;(find(view, 'config-server-keep-console')!.props.onClick as () => void)()
    expect(onResolve).toHaveBeenCalledWith('r1', 'console')
  })

  it('offers only the console\'s version for a secret\'s value', () => {
    const secret = server({ reachable: true, problem: 'runners-eu holds a secret\'s value in connections/billing.yaml at line 5 (password)', block: { kind: 'secret', files: ['connections/billing.yaml'], held: null, central: null } })
    const view = ConfigHistoryView(props({ servers: [secret] }))
    expect(renderToStaticMarkup(view)).toContain('holds a secret&#x27;s value')
    expect(find(view, 'config-server-keep-server')).toBeUndefined()
    expect(find(view, 'config-server-keep-console')).toBeDefined()
  })

  it('lists the instances of a group and the one in conflict', () => {
    const group = server({ reachable: true, behind: true, problem: null, instances: [
      { name: 'vm-a /data/config', held: 'b2c3d4e5f6a1', behind: false, checkedAt: '2026-12-03T10:05:00Z', problem: null },
      { name: 'vm-b /data/config', held: 'a1b2c3d4e5f6', behind: true, checkedAt: '2026-12-03T10:05:00Z', problem: 'vm-b /data/config is in conflict with its group' },
    ] })
    expect(instancesState(group)).toBe('2 instances, 1 behind')
    expect(instancesState(server())).toBeNull()
    const view = ConfigHistoryView(props({ servers: [group] }))
    expect(renderToStaticMarkup(view)).toContain('vm-b /data/config is in conflict with its group')
    expect(find(view, 'config-server-keep-console')).toBeDefined()
  })

  it('says each state in words', () => {
    expect(copyState(server({ behind: false, reachable: true }))).toBe('up to date')
    expect(copyState(server({ behind: true, reachable: true }))).toBe('behind')
    expect(copyState(server({ checkedAt: null }))).toBe('not checked yet')
    expect(copyState(server({ keepsCopy: false }))).toBe('keeps no copy')
  })
})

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
