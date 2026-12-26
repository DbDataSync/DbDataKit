import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import type { Approval } from '../agents'
import { ApprovalPrompt } from './AgentsPage'

const content = JSON.stringify({ schema: 'http-recording/1', channel: 'prod', entries: [{ request: { method: 'GET', url: 'https://api.supplier.example/v1/orders' }, response: { status: 200, json: { orders: [{ customer: 'Ana' }] } } }] })
const step = (args: Record<string, unknown>): Approval => ({
  id: 'a1', conversationId: null, person: 'ben', agent: 'claude', agentVersion: '1', origin: 'mcp', tool: 'recording_add_on_workspace', preview: `recording add ${JSON.stringify(args)}`,
  arguments: JSON.stringify(args), traits: 'writes-definitions', status: 'pending', requestedAt: '2026-12-26T10:00:00Z', answeredAt: null, answeredBy: null, note: null,
})

describe('the approval of an agent\'s step', () => {
  it('shows every request and answer of a recording the step would add, with the production warning, above the buttons', () => {
    const html = renderToStaticMarkup(<ApprovalPrompt approval={step({ project: 'orders', workspace: 'w1', path: 'tests/recordings/supplier.json', content })} onAnswer={() => {}} busy={false} />)
    expect(html).toContain('recording-review-exchange')
    expect(html).toContain('recording-review-production')
    expect(html).toContain('&quot;customer&quot;: &quot;Ana&quot;')
    expect(html.indexOf('recording-review')).toBeLessThan(html.indexOf('approval-approve'))
  })
  it('shows no review for any other step', () => {
    const html = renderToStaticMarkup(<ApprovalPrompt approval={step({ project: 'orders', workspace: 'w1', path: 'src/pull.csx', content: 'var x = 1;' })} onAnswer={() => {}} busy={false} />)
    expect(html).not.toContain('recording-review')
    expect(html).toContain('approval-approve')
  })
})
