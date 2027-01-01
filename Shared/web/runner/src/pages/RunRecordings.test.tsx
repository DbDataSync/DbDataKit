import { isValidElement, type ReactElement, type ReactNode } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { readRecording } from '@dbdatakit/shell'
import { RunRecordingsView, type OpenReview, type RunRecordingsViewProps } from './RunRecordings'

const recording = { slot: 'supplier', connection: 'supplier-api', entries: 3, size: 900, stopped: null, recorded: '2026-12-24T10:00:00Z' }
const origin = { instance: 'workspace-1', workspace: 'orders', project: 'orders', draft: 'ana-supplier' }
const text = JSON.stringify({ schema: 'http-recording/1', entries: [{ request: { method: 'GET', url: 'https://api.supplier.example/v1/orders' }, response: { status: 200, json: { orders: [1] } } }] })
const review: OpenReview = { slot: 'supplier', text, recording: readRecording(text)! }

function props(over: Partial<RunRecordingsViewProps> = {}): RunRecordingsViewProps {
  return { recordings: [recording], channel: 'dev', origin, canRead: true, maxDraftBytes: 1048576, paths: {}, review: null, opening: null, busySlot: null, added: null, failure: null, onPath: () => {}, onReview: () => {}, onCloseReview: () => {}, onAdd: () => {}, onDownload: () => {}, ...over }
}
const html = (over?: Partial<RunRecordingsViewProps>) => renderToStaticMarkup(RunRecordingsView(props(over)) ?? <></>)

function find(node: ReactNode, testId: string): ReactElement<Record<string, unknown>> | undefined {
  if (Array.isArray(node)) { for (const child of node) { const found = find(child, testId); if (found) return found } return undefined }
  if (!isValidElement(node)) return undefined
  const element = node as ReactElement<Record<string, unknown>>
  if (element.props['data-testid'] === testId) return element
  if (typeof element.type === 'function') return find((element.type as (p: unknown) => ReactNode)(element.props), testId)
  return find(element.props.children as ReactNode, testId)
}
const prop = (over: Partial<RunRecordingsViewProps>, id: string, name: string) => find(RunRecordingsView(props(over)), id)!.props[name]

describe('the recordings of a run', () => {
  it('offer a recording larger than a file of the draft may be for Download only', () => {
    const large = { ...recording, size: 1048577 }
    expect(find(RunRecordingsView(props({ recordings: [large], review })), 'runner-run-recording-add')).toBeUndefined()
    expect(find(RunRecordingsView(props({ recordings: [large] })), 'runner-run-recording-download')).toBeDefined()
    expect(html({ recordings: [large] })).toContain('Over the 1.0 MB a file of a draft may be')
    expect(find(RunRecordingsView(props({ recordings: [large], maxDraftBytes: null, review })), 'runner-run-recording-add')).toBeDefined()
  })
  it('show nothing for a run that was not recorded', () => {
    expect(RunRecordingsView(props({ recordings: [] }))).toBeNull()
  })
  it('offer Add only inside the review, under every request and answer of the recording', () => {
    const text = html()
    expect(text).toContain('3 requests, 900 B')
    expect(text).toContain('ana-supplier')
    expect(text).toContain('runner-run-recording-review')
    expect(text).not.toContain('runner-run-recording-add')
    expect(text).not.toContain('runner-run-recording-path')
    const opened: string[] = []
    ;(prop({ onReview: (slot) => opened.push(slot) }, 'runner-run-recording-review', 'onClick') as () => void)()
    expect(opened).toEqual(['supplier'])

    const reviewed = html({ review })
    expect(reviewed).toContain('recording-review-exchange')
    expect(reviewed.indexOf('recording-review-exchange')).toBeLessThan(reviewed.indexOf('runner-run-recording-add'))
    expect(prop({ review }, 'runner-run-recording-path', 'value')).toBe('tests/recordings/supplier.json')
    const added: string[] = []
    ;(prop({ review, onAdd: (slot) => added.push(slot) }, 'runner-run-recording-add', 'onClick') as () => void)()
    expect(added).toEqual(['supplier'])
  })
  it('review a recording of a run in production under a warning', () => {
    expect(html({ review, channel: 'prod' })).toContain('recording-review-production')
    expect(html({ review })).not.toContain('recording-review-production')
  })
  it('refuse a path outside tests/ before anything is sent', () => {
    expect(prop({ review, paths: { supplier: 'src/x.json' } }, 'runner-run-recording-add', 'disabled')).toBe(true)
    expect(html({ review, paths: { supplier: 'src/x.json' } })).toContain('runner-run-recording-path-why')
  })
  it('offer a review and a download, and no Add, when the version names no draft', () => {
    const text = html({ origin: null, review })
    expect(text).toContain('runner-run-recording-download')
    expect(text).toContain('recording-review')
    expect(text).not.toContain('runner-run-recording-add')
    expect(text).toContain('names no Workspace draft')
  })
  it('need the operator role to read a recording', () => {
    expect(prop({ canRead: false }, 'runner-run-recording-download', 'disabled')).toBe(true)
    expect(prop({ canRead: false }, 'runner-run-recording-review', 'disabled')).toBe(true)
    expect(html({ canRead: false })).toContain('needs the operator role')
  })
  it('say what an add did', () => {
    expect(html({ added: 'Added tests/recordings/supplier.json in the draft (900 bytes).' })).toContain('runner-run-recording-added')
  })
})
