import { describe, expect, it } from 'vitest'
import type { InstanceSummary } from './api'
import { CONSOLE_LOG, failureIdIn, logServices, nextBefore, noLogFilter, PAGE, searchInput, type LogEntry } from './logs'

const id = '7f3a2c09d1e84b5f9a6c3e2d1b0a9f8e'

describe('the Logs screen\'s search', () => {
  it('reads the id out of the words a person was shown, or takes the id itself', () => {
    expect(failureIdIn(`The statement was not accepted by the server. [db 42703] (failure ${id})`)).toBe(id)
    expect(failureIdIn(`  ${id} `)).toBe(id)
  })

  it('searches a failure by its id at any time, and anything else from the time asked', () => {
    expect(searchInput({ ...noLogFilter, failure: `(failure ${id})` })).toEqual({ failure: id, sort: 'newest', limit: PAGE, count_by: 'level' })
    expect(searchInput({ ...noLogFilter, level: 'warning', category: ' DbDataRunner.Engine ', text: 'regoin', countBy: 'hour', sort: 'level' }, 412))
      .toEqual({ from: '1h', level: 'warning', category: 'DbDataRunner.Engine', text: 'regoin', count_by: 'hour', sort: 'level', limit: PAGE, before: 412 })
    // "everything kept" reads from the start, not the last hour a bare search reads
    expect(searchInput({ ...noLogFilter, from: '' }).from).toBe('1970-01-01T00:00:00Z')
  })

  it('offers older entries only for a full page sorted newest first that does not hold them all', () => {
    const entry = (n: number): LogEntry => ({ id: n, at: '2026-12-24T09:00:00Z', level: 'information', category: 'x', event: null, message: 'm', exception: null, failure: null })
    const full = { entries: Array.from({ length: PAGE }, (_, i) => entry(1000 - i)), total: 250, counts: [] }
    expect(nextBefore(full, PAGE, 'newest')).toBe(1000 - PAGE + 1)
    expect(nextBefore(full, PAGE, 'oldest')).toBeNull()
    expect(nextBefore(full, 250, 'newest')).toBeNull()
    expect(nextBefore({ entries: [entry(1)], total: 1, counts: [] }, 1, 'newest')).toBeNull()
  })

  it('lists this console first, then each server by name', () => {
    const server = (id: string, name: string, reachable = true) => ({ id, name, reachable } as InstanceSummary)
    expect(logServices([server('r1', 'runner-b'), server('g1', 'gateway-a', false)])).toEqual([
      { id: CONSOLE_LOG, name: 'This console', reachable: true },
      { id: 'g1', name: 'gateway-a', reachable: false },
      { id: 'r1', name: 'runner-b', reachable: true },
    ])
  })
})
