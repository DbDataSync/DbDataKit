import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { RecordingReview } from './RecordingReview'
import { productionRecordingWarning, readRecording, recordingOfArguments } from './recordingReview'

const file = (over: Record<string, unknown> = {}) => JSON.stringify({
  schema: 'http-recording/1',
  endpoint: 'https://api.supplier.example/v1/',
  entries: [
    { request: { method: 'GET', url: 'https://api.supplier.example/v1/orders?page=1' }, response: { status: 200, headers: { 'Content-Type': 'application/json', 'X-Account': '***' }, json: { orders: [{ id: 1, customer: 'Ana' }] } } },
    { request: { method: 'GET', url: 'https://api.supplier.example/v1/logo' }, response: { status: 200, body_base64: 'AAECAwQF' } },
  ],
  ...over,
})

describe('the review of a recording', () => {
  it('reads each request and answer of the file, and refuses a text that is not one', () => {
    const recording = readRecording(file())!
    expect(recording.exchanges).toHaveLength(2)
    expect(recording.exchanges[0]).toMatchObject({ method: 'GET', url: 'https://api.supplier.example/v1/orders?page=1', status: 200, binary: false, requestBody: null })
    expect(recording.exchanges[0].body).toContain('"customer": "Ana"')
    expect(recording.exchanges[1]).toMatchObject({ binary: true, body: 'Not text: 6 bytes, kept as base64.' })
    expect(recording.channel).toBeNull()
    expect(readRecording('{"schema":"other/1","entries":[]}')).toBeNull()
    expect(readRecording('not json')).toBeNull()
  })
  it('shows every request and answer, with what the Runner took out marked as such', () => {
    const html = renderToStaticMarkup(<RecordingReview recording={readRecording(file())!}><button data-testid="add">Add</button></RecordingReview>)
    expect(html.match(/data-testid="recording-review-exchange"/g)).toHaveLength(2)
    expect(html).toContain('orders?page=1')
    expect(html).toContain('Answer 200')
    expect(html).toContain('X-Account')
    expect(html).toContain('data-testid="recording-review-secret"')
    expect(html).toContain('Request headers and body: not kept.')
    expect(html).toContain('Left out of every recording')
    expect(html.indexOf('recording-review-exchange')).toBeLessThan(html.indexOf('data-testid="add"'))
    expect(html).not.toContain('recording-review-production')
  })
  it('warns on a recording of production, from the file or from the run that made it', () => {
    expect(renderToStaticMarkup(<RecordingReview recording={readRecording(file({ channel: 'prod' }))!} />)).toContain('recording-review-production')
    expect(renderToStaticMarkup(<RecordingReview recording={readRecording(file())!} channel="prod" />)).toContain('production&#x27;s data')
    expect(renderToStaticMarkup(<RecordingReview recording={readRecording(file({ channel: 'prod' }))!} channel="dev" />)).toContain('recording-review-production')
    expect(productionRecordingWarning('dev')).toBeNull()
  })
  it('warns in each production channel of the install, whatever its name', () => {
    const channels = { channels: [{ name: 'live-eu', production: true, reads_from: null }, { name: 'live-us', production: true, reads_from: null }, { name: 'test', production: false, reads_from: 'live-eu' }], channel_when_none_named: null, is_default: false, problem: null }
    expect(productionRecordingWarning('live-us', channels)).toContain('live-us, a production channel')
    expect(productionRecordingWarning('prod', channels)).toBeNull()
    expect(renderToStaticMarkup(<RecordingReview recording={readRecording(file({ channel: 'live-eu' }))!} channels={channels} />)).toContain('recording-review-production')
  })
  it('finds the recording an agent\'s step would add in the step\'s arguments, and nothing in any other step', () => {
    expect(recordingOfArguments(JSON.stringify({ project: 'orders', workspace: 'w1', path: 'tests/recordings/supplier.json', content: file({ channel: 'prod' }) }))?.channel).toBe('prod')
    expect(recordingOfArguments(JSON.stringify({ path: 'src/x.csx', content: 'var x = 1;' }))).toBeNull()
    expect(recordingOfArguments(null)).toBeNull()
  })
})
