import { describe, expect, it } from 'vitest'
import { COMPLETED_WITH_FAILURES, isBadOutcome, outcomeText, RUN_OUTCOMES, SUCCEEDED } from './runOutcomes'

describe('run outcomes', () => {
  it('lists the words the Runner answers, with underscores between words', () => {
    expect(RUN_OUTCOMES).toEqual(['running', 'succeeded', 'completed_with_failures', 'failed', 'stopped', 'interrupted'])
  })

  it('says an outcome in words', () => {
    expect(outcomeText(COMPLETED_WITH_FAILURES)).toBe('Completed with failures')
    expect(outcomeText(SUCCEEDED)).toBe('Succeeded')
    expect(outcomeText('')).toBe('')
  })

  it('marks the outcomes somebody should look at', () => {
    expect(RUN_OUTCOMES.filter(isBadOutcome)).toEqual(['completed_with_failures', 'failed', 'interrupted'])
  })
})
