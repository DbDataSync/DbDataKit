import { isValidElement, type ReactElement, type ReactNode } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it, vi } from 'vitest'
import { OutboundListView, type OutboundListViewProps, type OutboundState } from './OutboundList'
import { outboundEntries, outboundEntryProblem } from './outboundEntries'

const state: OutboundState = {
  restricted: true,
  entries: ['https://api.nuget.org', 'ssh://github.com'],
  additions: [{ reason: 'the console this server joined', destination: 'console.internal:8790' }],
}

const props = (over: Partial<OutboundListViewProps> = {}): OutboundListViewProps => ({
  server: 'the Runner', state, loading: false, error: null, canEdit: true, restricted: true, text: 'https://api.nuget.org\nssh://github.com', busy: false, done: null, cutOff: null,
  onRestricted: () => {}, onText: () => {}, onSave: () => {}, onConfirm: () => {}, onCancel: () => {}, ...over,
})

function find(node: ReactNode, testId: string): ReactElement<Record<string, unknown>> | undefined {
  if (Array.isArray(node)) { for (const child of node) { const found = find(child, testId); if (found) return found } return undefined }
  if (!isValidElement(node)) return undefined
  const element = node as ReactElement<Record<string, unknown>>
  if (element.props['data-testid'] === testId) return element
  return find(element.props.children as ReactNode, testId)
}

const html = (over?: Partial<OutboundListViewProps>) => renderToStaticMarkup(OutboundListView(props(over)))

describe('an outbound entry as the server reads it', () => {
  it('takes scheme://host[:port] and says what is wrong with anything else', () => {
    for (const ok of ['https://api.nuget.org', 'ssh://github.com', 'tcp://db.internal:5432', 'https://*.githubusercontent.com', 'http://[::1]:8080', 'git://127.0.0.1:9418']) expect(outboundEntryProblem(ok)).toBeNull()
    expect(outboundEntryProblem('api.nuget.org')).toContain('has no scheme')
    expect(outboundEntryProblem('ftp://files.example.com')).toContain('none of http, https, ssh, git, tcp')
    expect(outboundEntryProblem('https://api.nuget.org/v3/index.json')).toContain('no path')
    expect(outboundEntryProblem('tcp://db.internal')).toContain('needs a port')
    expect(outboundEntryProblem('https://*.com')).toContain('wildcard')
    expect(outboundEntryProblem('https://api.nuget.org:99999')).toContain('from 1 to 65535')
  })

  it('reads one entry a line and leaves blank lines out', () => {
    expect(outboundEntries(' https://a.example.com \n\n ssh://github.com\r\n')).toEqual(['https://a.example.com', 'ssh://github.com'])
  })
})

describe('the outbound list of a server', () => {
  it('says what the file holds and shows what the server added itself', () => {
    const text = html()
    expect(text).toContain('list has 2 destinations; the Runner connects only to them')
    expect(text).toContain('console.internal:8790')
    expect(text).toContain('added by the service: the console this server joined')
    expect(html({ state: { ...state, restricted: false, entries: null }, restricted: false })).toContain('The group has no outbound list: the Runner connects anywhere.')
  })

  it('flags the connections the list leaves out, and asks before a list that cuts one off is saved', () => {
    const flagged = html({ state: { ...state, connections: [{ connection: 'erp', destination: 'sql01.internal:1433', problem: 'sql01.internal:1433 is not on the outbound list, so the connection is refused.' }] } })
    expect(flagged).toContain('data-connection="erp"')
    expect(flagged).toContain('sql01.internal:1433')
    const onConfirm = vi.fn()
    const view = OutboundListView(props({ cutOff: [{ connection: 'erp', destination: 'sql01.internal:1433', problem: 'x' }], onConfirm }))
    expect(find(view, 'outbound-save')!.props.disabled).toBe(true)
    ;(find(view, 'outbound-confirm')!.props.onClick as () => void)()
    expect(onConfirm).toHaveBeenCalled()
    expect(renderToStaticMarkup(view)).toContain('This list cuts off 1 connection')
  })

  it('names a wrong entry and does not save until it is fixed', () => {
    const text = html({ text: 'https://api.nuget.org/v3/index.json' })
    expect(text).toContain('data-testid="outbound-problem"')
    expect(find(OutboundListView(props({ text: 'https://api.nuget.org/v3/index.json' })), 'outbound-save')!.props.disabled).toBe(true)
  })

  it('switches between connecting anywhere and the list, and saves', () => {
    const onRestricted = vi.fn()
    const onSave = vi.fn()
    const view = OutboundListView(props({ onRestricted, onSave }))
    ;(find(view, 'outbound-mode-any')!.props.onChange as () => void)()
    expect(onRestricted).toHaveBeenCalledWith(false)
    ;(find(view, 'outbound-save')!.props.onClick as () => void)()
    expect(onSave).toHaveBeenCalled()
    expect(html({ restricted: false })).not.toContain('data-testid="outbound-entries"')
  })

  it('shows the list to a person without the admin role and offers no save', () => {
    const text = html({ canEdit: false })
    expect(text).toContain('Changing the list needs the admin role on this server.')
    expect(text).not.toContain('data-testid="outbound-save"')
  })
})
