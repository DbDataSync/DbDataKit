import { describe, expect, it } from 'vitest'
import type { ReleaseChannels } from './channels'
import { isProduction, PRODUCTION, productionChannels, readsFrom, sortChannels } from './channels'

// an install whose production channels are live-eu and live-us, with no channel named prod
const LIVE: ReleaseChannels = {
  channels: [
    { name: 'test-eu', production: false, reads_from: 'live-eu' },
    { name: 'live-eu', production: true, reads_from: null },
    { name: 'live-us', production: true, reads_from: null },
    { name: 'test-us', production: false, reads_from: 'live-us' },
  ],
  channel_when_none_named: null,
  is_default: false,
  problem: null,
}

describe('isProduction', () => {
  it('reads the production setting of the list, not the name', () => {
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

  it('sorts the production channels first, then the others in the list order, then the rest by name', () => {
    expect(sortChannels(LIVE, ['zz', 'test-us', 'aa', 'live-us', 'test-eu', 'live-eu'])).toEqual(['live-eu', 'live-us', 'test-eu', 'test-us', 'aa', 'zz'])
  })
})
