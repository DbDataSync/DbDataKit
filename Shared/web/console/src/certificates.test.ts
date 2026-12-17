import { describe, expect, it } from 'vitest'
import { certificateLine, listedFingerprints, ownCertificateLine } from './certificates'

const old = { fingerprint: 'a'.repeat(64), added: '2026-01-05T08:00:00Z', expires: '2027-01-05T08:00:00Z', seen: '2026-12-10T10:00:00Z', current: false }
const renewed = { fingerprint: 'b'.repeat(64), added: '2026-12-10T10:00:00Z', expires: '2027-12-10T10:00:00Z', seen: '2026-12-10T10:00:00Z', current: true }

describe('the certificate on the Servers page', () => {
  it('says when the certificate ends and when the console renewed it', () => {
    expect(certificateLine({ notAfter: '2027-12-10T10:00:00Z', renewed: '2026-12-10T10:00:00Z', checked: null, trusted: [renewed], warning: null, problem: null }))
      .toBe('Certificate ends 2027-12-10, renewed 2026-12-10')
    expect(certificateLine({ notAfter: '2027-01-05T08:00:00Z', renewed: null, checked: null, trusted: [old], warning: null, problem: null }))
      .toBe('Certificate ends 2027-01-05, not renewed by this console yet')
    expect(certificateLine(null)).toBeNull()
    expect(certificateLine({ notAfter: null, renewed: null, checked: null, trusted: [old], warning: null, problem: null })).toBeNull()
  })

  it('lists the presented certificate first and every other one until it ends', () => {
    expect(listedFingerprints({ notAfter: null, renewed: null, checked: null, trusted: [old, renewed], warning: null, problem: null }))
      .toEqual([`${'b'.repeat(16)}… (presented), ends 2027-12-10`, `${'a'.repeat(16)}…, ends 2027-01-05`])
  })

  it("warns about the console's own certificate only inside its window when the renewal stopped", () => {
    expect(ownCertificateLine({ present: true, not_after: '2027-01-05T08:00:00Z', days_left: 20, renew_before_days: 30, problem: 'waiting to switch' }).warning)
      .toBe('It has not been renewed yet: waiting to switch')
    expect(ownCertificateLine({ present: true, not_after: '2027-12-05T08:00:00Z', days_left: 300, renew_before_days: 30, problem: null }).warning).toBeNull()
    expect(ownCertificateLine({ present: false, renew_before_days: 30 }).text).toContain('no certificate')
  })
})
