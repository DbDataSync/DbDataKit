import { describe, expect, it } from 'vitest'
import { allowBody, takeBackBody, runIsolationText, versionIsolationText, waitingText } from './isolation'

describe('how a run and a version run', () => {
  it('says the label of a run with who allowed it', () => {
    expect(runIsolationText({ isolation_label: 'Unsandboxed (allowed)', isolation_note: 'allowed by ana on 2026-12-03' })).toBe('Unsandboxed (allowed): allowed by ana on 2026-12-03')
    expect(runIsolationText({ isolation_label: 'Sandboxed', isolation_note: null })).toBe('Sandboxed')
    expect(runIsolationText({ isolation_label: null, isolation_note: null })).toBe('')
  })

  it('says how a version runs, in which channels and by whom it was allowed, and which tasks keep it waiting', () => {
    expect(versionIsolationText({ runs_as: 'unsandboxed', label: 'Unsandboxed (allowed)', allowed_in: [{ channel: 'test', allowed_by: 'ana', allowed_at: '2026-12-03T10:00:00Z' }] }))
      .toBe('Unsandboxed (allowed); allowed in test by ana on 2026-12-03')
    expect(versionIsolationText({ runs_as: 'waiting', label: 'Waiting for an administrator to allow it unsandboxed', tasks_not_hosted: ['pull'], allowed_in: [{ channel: 'test', allowed_by: 'ana', allowed_at: '2026-12-03T10:00:00Z' }], waiting_channels: ['prod'] }))
      .toBe('Waiting for an administrator to allow it unsandboxed (not written for hosted connections: pull); allowed in test by ana on 2026-12-03')
    expect(versionIsolationText({ runs_as: 'sandboxed', label: 'Sandboxed' })).toBe('Sandboxed')
    expect(versionIsolationText(null)).toBe('')
  })

  it('names the waiting versions of a package, and nothing when none waits', () => {
    expect(waitingText({ waiting_versions: [3, 4] })).toBe('Waiting for an administrator to allow unsandboxed: v3, v4')
    expect(waitingText({ waiting_versions: [] })).toBeNull()
    expect(waitingText({})).toBeNull()
  })

  it('allows exactly one version in one channel', () => {
    expect(allowBody('supplier-orders', 'test', 4)).toEqual({ package: 'supplier-orders', channel: 'test', version: 4, confirm: true })
    expect(takeBackBody('supplier-orders', 'test', 4)).toEqual({ package: 'supplier-orders', channel: 'test', version: 4, revoke: true })
  })
})
