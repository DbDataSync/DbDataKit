import { describe, expect, it } from 'vitest'
import type { ReleaseChannels } from './channels'
import { isProduction, PRODUCTION, productionChannels, readsFrom, sortChannels } from './channels'

// an install whose production channels are live-eu and live-us, with no channel named prod
const LIVE: ReleaseChannels = {
  channels: [
    { name: 'test-eu', kind: 'test', may_read: ['live-eu'] },
    { name: 'live-eu', kind: 'production', may_read: [] },
    { name: 'live-us', kind: 'production', may_read: [] },
    { name: 'test-us', kind: 'test', may_read: ['live-us'] },
  ],
  channel_when_none_named: null,
  problem: null,
}

describe('isProduction', () => {
  it('reads the kind of the channel, not the name', () => {
    expect(isProduction(LIVE, 'live-eu')).toBe(true)
    expect(isProduction(LIVE, 'live-us')).toBe(true)
    expect(isProduction(LIVE, 'test-eu')).toBe(false)
    expect(isProduction(LIVE, PRODUCTION)).toBe(false)
    expect(isProduction(LIVE, null)).toBe(false)
    expect(isProduction(LIVE, undefined)).toBe(false)
  })

  it('answers as a new install until the list arrives', () => {
    expect(isProduction(undefined, PRODUCTION)).toBe(true)
    expect(isProduction(undefined, 'dev')).toBe(false)
    expect(isProduction(undefined, 'Prod')).toBe(false)
  })
})

describe('the list', () => {
  it('names its production channels and what each other channel reads from', () => {
    expect(productionChannels(LIVE)).toEqual(['live-eu', 'live-us'])
    expect(readsFrom(LIVE, 'test-us')).toBe('live-us')
    expect(readsFrom(LIVE, 'live-eu')).toBe('live-eu')
    expect(readsFrom(LIVE, 'nowhere')).toBeNull()
  })

  it('reads the first production channel may_read names, and none when it names no production channel', () => {
    const list: ReleaseChannels = {
      channels: [{ name: 'prod', kind: 'production', may_read: [] }, { name: 'test', kind: 'test', may_read: ['dev', 'prod'] }, { name: 'dev', kind: 'development', may_read: [] }],
      channel_when_none_named: 'prod', problem: null,
    }
    expect(readsFrom(list, 'test')).toBe('prod')
    expect(readsFrom(list, 'dev')).toBeNull()
    expect(isProduction(list, 'dev')).toBe(false)
  })

  it('sorts the production channels first, then the others in the list order, then the rest by name', () => {
    expect(sortChannels(LIVE, ['zz', 'test-us', 'aa', 'live-us', 'test-eu', 'live-eu'])).toEqual(['live-eu', 'live-us', 'test-eu', 'test-us', 'aa', 'zz'])
  })
})
