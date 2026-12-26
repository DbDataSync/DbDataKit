import { describe, expect, it } from 'vitest'
import { recordingPath, recordingPathProblem, recordingText, recordingWarning } from './recordings'

describe('recordings of a run', () => {
  it('are made in every channel, with a warning in production that says what the recording holds and where it can go', () => {
    expect(recordingWarning('dev')).toBeNull()
    expect(recordingWarning('test')).toBeNull()
    expect(recordingWarning('prod')).toContain('customer data')
    expect(recordingWarning('prod')).toContain('every viewer of the project')
    expect(recordingWarning('prod')).toContain("until the Runner group's retention removes it (30 days unless state.retention")
    expect(recordingWarning('prod')).not.toContain('history')
  })
  it('go under tests/ by default, and a path outside it is refused before anything is sent', () => {
    expect(recordingPath('supplier')).toBe('tests/recordings/supplier.json')
    expect(recordingPath('a b/c')).toBe('tests/recordings/a-b-c.json')
    expect(recordingPathProblem('tests/recordings/supplier.json')).toBeNull()
    expect(recordingPathProblem('src/supplier.json')).toContain('under tests/')
    expect(recordingPathProblem('tests/../secrets.json')).toContain('..')
    expect(recordingPathProblem('tests/')).toContain('under tests/')
  })
  it('say how many requests were kept and why recording stopped early', () => {
    const r = { slot: 'supplier', connection: 'supplier-api', entries: 1, size: 2048, stopped: null, recorded: '2026-12-24T10:00:00Z' }
    expect(recordingText(r)).toBe('1 request, 2.0 KB')
    expect(recordingText({ ...r, entries: 3, size: 100, stopped: 'the recording reached 786432 bytes' })).toBe('3 requests, 100 B; recording stopped early: the recording reached 786432 bytes')
  })
})
