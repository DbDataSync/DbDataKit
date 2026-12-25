import { describe, expect, it } from 'vitest'
import { isProduction, PRODUCTION } from './channels'

describe('isProduction', () => {
  it('is true for the production channel only', () => {
    expect(isProduction(PRODUCTION)).toBe(true)
    expect(isProduction('dev')).toBe(false)
    expect(isProduction('Prod')).toBe(false)
    expect(isProduction(null)).toBe(false)
    expect(isProduction(undefined)).toBe(false)
  })
})
