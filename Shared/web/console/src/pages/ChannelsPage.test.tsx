import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { ApiError } from '@dbdatakit/shell'
import { ChannelsView, type ChannelsViewProps } from './ChannelsPage'

const props = (over: Partial<ChannelsViewProps> = {}): ChannelsViewProps => ({
  list: undefined,
  rows: [{ name: 'live-eu', production: true, readsFrom: '' }, { name: 'live-us', production: true, readsFrom: '' }, { name: 'test-us', production: false, readsFrom: 'live-us' }],
  canEdit: true, busy: false, dirty: true, saved: false, failure: null,
  onChange: () => {}, onSave: () => {}, onConfirm: () => {}, onReset: () => {},
  ...over,
})

describe('the Channels page', () => {
  it('lists each channel with its production mark and what it reads from', () => {
    const html = renderToStaticMarkup(<ChannelsView {...props()} />)
    expect(html).toContain('data-channel="live-us" data-production="true"')
    expect(html).toContain('data-channel="test-us" data-production="false"')
    expect(html).not.toContain('channels-why')
  })
  it('says why the list cannot be saved yet, naming the channel', () => {
    const html = renderToStaticMarkup(<ChannelsView {...props({ rows: [...props().rows, { name: 'test-eu', production: false, readsFrom: '' }] })} />)
    expect(html).toContain("Choose the production channel &#x27;test-eu&#x27; reads from")
  })
  it('shows the list read only to a person who is not an administrator, and the problem of a file that does not read', () => {
    const html = renderToStaticMarkup(<ChannelsView {...props({ canEdit: false, list: { channels: [], channel_when_none_named: 'prod', is_default: false, problem: 'channels.yaml line 3: no production channel.' } })} />)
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
})
