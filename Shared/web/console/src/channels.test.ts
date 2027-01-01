import { describe, expect, it } from 'vitest'
import { ApiError } from '@dbdatakit/shell'
import { channelRows, channelsBody, channelsProblem, CONFIRM_LEAVING, leavingWarning, removeChannel, renameChannel, type ChannelRow } from './channels'

const row = (name: string, kind: ChannelRow['kind'] = 'development', ...mayRead: string[]): ChannelRow => ({ name, kind, mayRead })

describe('the Channels form', () => {
  it('reads the list the console holds into rows', () => {
    expect(channelRows({ channels: [{ name: 'live-eu', kind: 'production', may_read: [] }, { name: 'test-eu', kind: 'test', may_read: ['live-eu'] }], channel_when_none_named: null, problem: null }))
      .toEqual([row('live-eu', 'production'), row('test-eu', 'test', 'live-eu')])
  })

  it('takes two production channels and channels that may read any channel of the list', () => {
    const rows = [row('live-eu', 'production'), row('live-us', 'production', 'live-eu'), row('test-eu', 'test', 'live-eu'), row('dev', 'development', 'test-eu', 'live-us')]
    expect(channelsProblem(rows)).toBeNull()
    expect(channelsBody(rows)).toEqual([
      { name: 'live-eu', kind: 'production', may_read: [] }, { name: 'live-us', kind: 'production', may_read: ['live-eu'] },
      { name: 'test-eu', kind: 'test', may_read: ['live-eu'] }, { name: 'dev', kind: 'development', may_read: ['test-eu', 'live-us'] },
    ])
  })

  it('says what is wrong, naming the channel', () => {
    expect(channelsProblem([])).toContain('at least one channel')
    expect(channelsProblem([row('dev')])).toContain('Give at least one channel the kind production')
    expect(channelsProblem([row('Live', 'production')])).toContain("'Live' is not a channel name")
    expect(channelsProblem([row('prod', 'production'), row('prod')])).toContain("'prod' is listed twice")
    expect(channelsProblem([row('prod', 'production'), row('test', 'test', 'nowhere')])).toContain("'test' may read 'nowhere'")
    expect(channelsProblem([row('prod', 'production'), row('dev')])).toBeNull()      // may_read may be empty: the channel then reads no other channel's data
  })

  it('keeps may_read in step when a channel is renamed or removed', () => {
    const rows = [row('prod', 'production'), row('test', 'test', 'prod'), row('dev', 'development', 'prod', 'test')]
    expect(renameChannel(rows, 0, 'live')).toEqual([row('live', 'production'), row('test', 'test', 'live'), row('dev', 'development', 'live', 'test')])
    expect(removeChannel(rows, 1)).toEqual([row('prod', 'production'), row('dev', 'development', 'prod')])
  })

  it("reads the console's warning from a save refused until the person confirms leaving out a channel", () => {
    const warning = "The list leaves out 'test'. What each Gateway and Runner holds under that name stays there and is not renamed."
    expect(leavingWarning(new ApiError(409, warning, { error: warning, code: CONFIRM_LEAVING }))).toBe(warning)
    expect(leavingWarning(new ApiError(409, 'served', { error: 'served', code: 'served' }))).toBeNull()
    expect(leavingWarning(new Error('no'))).toBeNull()
  })
})
