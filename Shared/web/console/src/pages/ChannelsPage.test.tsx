import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { ApiError } from '@dbdatakit/shell'
import { ChannelsView, OrphansView, type ChannelsViewProps } from './ChannelsPage'

const props = (over: Partial<ChannelsViewProps> = {}): ChannelsViewProps => ({
  list: undefined,
  rows: [{ name: 'live-eu', kind: 'production', mayRead: [] }, { name: 'live-us', kind: 'production', mayRead: [] }, { name: 'test-us', kind: 'test', mayRead: ['live-us'] }],
  canEdit: true, busy: false, dirty: true, saved: false, failure: null,
  onChange: () => {}, onSave: () => {}, onConfirm: () => {}, onReset: () => {},
  ...over,
})

describe('the Channels page', () => {
  it('lists each channel with its kind and the channels it may read', () => {
    const html = renderToStaticMarkup(<ChannelsView {...props()} />)
    expect(html).toContain('data-channel="live-us" data-kind="production"')
    expect(html).toContain('data-channel="test-us" data-kind="test"')
    expect(html).toContain('data-testid="channels-kind"')
    expect(html).toContain('data-testid="channels-may-read-channel" data-other="live-us" checked=""')
    expect(html).not.toContain('channels-why')
  })
  it('says why the list cannot be saved yet, naming the channel', () => {
    const html = renderToStaticMarkup(<ChannelsView {...props({ rows: [{ name: 'dev', kind: 'development', mayRead: [] }] })} />)
    expect(html).toContain('Give at least one channel the kind production')
  })
  it('shows the list read only to a person who is not an administrator, and the problem of a file that does not read', () => {
    const html = renderToStaticMarkup(<ChannelsView {...props({ canEdit: false, list: { channels: [], channel_when_none_named: 'prod', problem: 'lifecycles/default.yaml line 3: no channel of kind production.' } })} />)
    expect(html).toContain('channels-read-only')
    expect(html).not.toContain('channels-save')
    expect(html).toContain('channels-file-problem')
  })
  it("shows the console's warning about a channel the list leaves out, with the button that saves anyway", () => {
    const warning = "The list leaves out 'test'. What each Gateway and Runner holds under that name stays there and is not renamed."
    const html = renderToStaticMarkup(<ChannelsView {...props({ failure: new ApiError(409, warning, { error: warning, code: 'confirm' }) })} />)
    expect(html).toContain('channels-leaving')
    expect(html).toContain('channels-confirm-leaving')
    expect(html).toContain('The list leaves out &#x27;test&#x27;')
  })
  it("fixes the name of a channel the console holds, says a channel can't be renamed when one is left out and another added, and shows the console's refusal", () => {
    const list = { channels: [{ name: 'prod', kind: 'production' as const, may_read: [] }, { name: 'test', kind: 'test' as const, may_read: ['prod'] }], channel_when_none_named: 'prod', problem: null }
    const prod = { name: 'prod', kind: 'production' as const, mayRead: [], held: true }
    const test = { name: 'test', kind: 'test' as const, mayRead: ['prod'], held: true }
    const qa = { name: 'qa', kind: 'test' as const, mayRead: ['prod'] }
    const renamed = renderToStaticMarkup(<ChannelsView {...props({ list, rows: [prod, qa] })} />)
    expect(renamed).toContain('data-testid="channels-name-fixed">prod<')
    expect(renamed).toContain('value="qa"')
    expect(renamed).toContain('A channel can&#x27;t be renamed. To put &#x27;qa&#x27; in place of &#x27;test&#x27;')
    expect(renamed).toMatch(/data-testid="channels-save"[^>]*disabled|disabled=""[^>]*data-testid="channels-save"/)
    // qa added in one save, test left out in the next: neither is refused
    expect(renderToStaticMarkup(<ChannelsView {...props({ list, rows: [prod, test, qa] })} />)).not.toContain('channels-why')
    expect(renderToStaticMarkup(<ChannelsView {...props({ list, rows: [prod] })} />)).not.toContain('channels-why')
    const refusal = "The list leaves out 'test' and adds 'qa' in one save. A channel can't be renamed."
    const refused = renderToStaticMarkup(<ChannelsView {...props({ list, rows: [prod, test], failure: new ApiError(409, refusal, { error: refusal, code: 'rename' }) })} />)
    expect(refused).toContain('A channel can&#x27;t be renamed.')
    expect(refused).not.toContain('channels-leaving')
  })
  it('lists what is left under a channel off the list with its server and its lifecycle and channel, offers each channel of the list to move it to, and names a server that did not answer', () => {
    const html = renderToStaticMarkup(
      <OrphansView
        orphans={{
          items: [
            { server: 'r1', server_name: 'Plant', lifecycle: 'default', channel: 'test', what: 'version', kind: 'integration', name: 'crm-sync', slot: null, detail: 'version 3 served' },
            { server: 'g1', server_name: 'Edge gateway', channel: 'test', what: 'app-instance', kind: null, name: 'notes-test', slot: null, detail: 'runs the app notes' },
          ],
          not_read: [{ server: 'r2', server_name: 'Plant 2', problem: 'Plant 2 did not answer.' }],
        }}
        channels={['prod', 'qa']} busy={false} done={null} failure={null} onMove={() => {}} onRemove={() => {}}
      />,
    )
    expect(html).toContain('data-what="version" data-server="Plant"')
    expect(html).toContain('integration crm-sync')
    expect(html).toContain('default / test')
    expect(html).toContain('app instance notes-test')
    expect(html).toContain('<option value="qa">qa</option>')
    expect(html).toContain('channels-orphan-move')
    expect(html).toContain('Plant 2 did not answer. What it holds is not listed.')
  })
  it('warns before a move into a production channel, naming the channel, the server and the item, and offers to confirm a preflight that found errors', () => {
    const item = { server: 'r1', server_name: 'Plant', channel: 'test', what: 'version', kind: 'integration', name: 'crm-sync', slot: null, detail: 'version 3 served' }
    const view = (failure: unknown, lastMove: { item: typeof item; to: string } | null = null) => renderToStaticMarkup(
      <OrphansView orphans={{ items: [item], not_read: [] }} channels={['prod', 'qa']} production={['prod']} busy={false} done={null} failure={failure} onMove={() => {}} onRemove={() => {}} lastMove={lastMove} />,
    )
    const warned = view(null)
    expect(warned).toContain('channels-orphan-production')
    expect(warned).toContain('&#x27;prod&#x27; is a production channel: moving integration crm-sync on Plant puts it in production.')
    const outside = renderToStaticMarkup(<OrphansView orphans={{ items: [item], not_read: [] }} channels={['qa', 'prod']} production={['prod']} busy={false} done={null} failure={null} onMove={() => {}} onRemove={() => {}} />)
    expect(outside).not.toContain('channels-orphan-production')

    const refused = new ApiError(409, 'The preflight of version 4 found 1 error.', { error: 'The preflight of version 4 found 1 error.', code: 'preflight' })
    const confirming = view(refused, { item, to: 'prod' })
    expect(confirming).toContain('channels-orphan-confirm-preflight')
    expect(confirming).toContain('The preflight of version 4 found 1 error.')
  })
  it('offers to confirm the evaluation warning of an agent moved below the new channel\'s minimum', () => {
    const agent = { server: 'r1', server_name: 'Plant', channel: 'test', what: 'version', kind: 'agent', name: 'triage', slot: null, detail: 'version 3 served' }
    const warning = 'triage version 3 of test on Plant has never been evaluated, and a minimum evaluation score of 0.80 is set for prod. To promote it anyway, send the promotion again confirming the evaluation.'
    const held = new ApiError(409, warning, { error: warning, code: 'evaluation' })
    const html = renderToStaticMarkup(
      <OrphansView orphans={{ items: [agent], not_read: [] }} channels={['prod']} production={['prod']} busy={false} done={null} failure={held} onMove={() => {}} onRemove={() => {}} lastMove={{ item: agent, to: 'prod' }} />,
    )
    expect(html).toContain('channels-orphan-confirm-evaluation')
    expect(html).toContain('has never been evaluated, and a minimum evaluation score of 0.80 is set for prod.')
    expect(html).not.toContain('channels-orphan-confirm-preflight')
  })
  it('says when nothing is left under a channel off the list', () => {
    const html = renderToStaticMarkup(<OrphansView orphans={{ items: [], not_read: [] }} channels={['prod']} busy={false} done={null} failure={null} onMove={() => {}} onRemove={() => {}} />)
    expect(html).toContain('channels-orphans-none')
  })
})
