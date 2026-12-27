import { describe, expect, it } from 'vitest'
import { ApiError } from '@dbdatakit/shell'
import { channelRows, channelsBody, channelsProblem, CONFIRM_LEAVING, leavingWarning, type ChannelRow } from './channels'

const row = (name: string, production = false, readsFrom = ''): ChannelRow => ({ name, production, readsFrom })

describe('the Channels form', () => {
  it('reads the list the console holds into rows', () => {
    expect(channelRows({ channels: [{ name: 'live-eu', production: true, reads_from: null }, { name: 'test-eu', production: false, reads_from: 'live-eu' }], channel_when_none_named: null, is_default: false, problem: null }))
      .toEqual([row('live-eu', true), row('test-eu', false, 'live-eu')])
  })

  it('takes two production channels when each other channel names the one it reads from', () => {
    const rows = [row('live-eu', true), row('live-us', true), row('test-eu', false, 'live-eu'), row('test-us', false, 'live-us')]
    expect(channelsProblem(rows)).toBeNull()
    expect(channelsBody(rows)).toEqual([
      { name: 'live-eu', production: true, reads_from: null }, { name: 'live-us', production: true, reads_from: null },
      { name: 'test-eu', production: false, reads_from: 'live-eu' }, { name: 'test-us', production: false, reads_from: 'live-us' },
    ])
  })

  it('says what is wrong, naming the channel', () => {
    expect(channelsProblem([])).toContain('at least one channel')
    expect(channelsProblem([row('dev')])).toContain('Mark at least one channel as production')
    expect(channelsProblem([row('Live', true)])).toContain("'Live' is not a channel name")
    expect(channelsProblem([row('prod', true), row('prod')])).toContain("'prod' is listed twice")
    expect(channelsProblem([row('live-eu', true), row('live-us', true), row('test')])).toContain("Choose the production channel 'test' reads from")
    expect(channelsProblem([row('live-eu', true), row('test', false, 'dev')])).toContain("'dev', which is not a production channel")
    expect(channelsProblem([row('prod', true), row('dev')])).toBeNull()      // with one production channel, reads_from may be left out
  })

  it("reads the console's warning from a save refused until the person confirms leaving out a channel", () => {
    const warning = "The list leaves out 'test'. What each Gateway and Runner holds under that name stays there and is not renamed."
    expect(leavingWarning(new ApiError(409, warning, { error: warning, code: CONFIRM_LEAVING }))).toBe(warning)
    expect(leavingWarning(new ApiError(409, 'served', { error: 'served', code: 'served' }))).toBeNull()
    expect(leavingWarning(new Error('no'))).toBeNull()
  })
})
