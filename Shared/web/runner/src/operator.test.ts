import { describe, expect, it } from 'vitest'
import type { RunUnit } from './api'
import { durationText, parseStepResult, sortUnits, stepBlock, unitsLine, unitStateText } from './operator'

const unit = (over: Partial<RunUnit>): RunUnit => ({ name: 'table', key: 'a', state: 'completed', attempt: 1, started: '2026-11-12T10:00:00Z', completed: null, duration_ms: null, rows: null, counts: {}, error: null, ...over })

describe('units', () => {
  it('words the states and the durations', () => {
    expect(unitStateText('started')).toBe('running')
    expect(unitStateText('completed')).toBe('done')
    expect(unitStateText('weird')).toBe('weird')
    expect([durationText(null), durationText(120), durationText(3400), durationText(180_000)]).toEqual(['', '120 ms', '3.4 s', '3 min'])
  })
  it('sums the table in one line', () => {
    expect(unitsLine({ total: 0, done: 0, skipped: 0, failed: 0, running: 0 })).toBe('The run kept no units.')
    expect(unitsLine({ total: 1, done: 1, skipped: 0, failed: 0, running: 0 })).toBe('1 unit: 1 done')
    expect(unitsLine({ total: 4, done: 1, skipped: 1, failed: 1, running: 1 })).toBe('4 units: 1 done, 1 running, 1 failed, 1 not run')
  })
  it('puts failed units first, then running ones, and keeps the order otherwise', () => {
    const sorted = sortUnits([unit({ key: 'a' }), unit({ key: 'b', state: 'started' }), unit({ key: 'c', state: 'failed' }), unit({ key: 'd' })])
    expect(sorted.map((u) => u.key)).toEqual(['c', 'b', 'a', 'd'])
  })
})

describe('the answer for a step in doubt', () => {
  it('needs valid JSON only when the step happened, and empty is no value', () => {
    expect(stepBlock({ happened: false, result: 'not json', retry: true })).toBeNull()
    expect(stepBlock({ happened: true, result: '', retry: true })).toBeNull()
    expect(stepBlock({ happened: true, result: '{"id": 7}', retry: true })).toBeNull()
    expect(stepBlock({ happened: true, result: '{oops', retry: true })).toContain('not JSON')
    expect(parseStepResult(' 42 ')).toEqual({ ok: true, value: 42 })
    expect(parseStepResult('')).toEqual({ ok: true, value: null })
  })
})

