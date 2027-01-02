import { describe, expect, it } from 'vitest'
import { certificateLine, issuedCertificates, ownCertificateLine } from './certificates'

const newest = { peer: 'spiffe://suite.test/runner/main/r-1', issued: '2026-12-10T10:00:00Z', notAfter: '2027-01-09T10:00:00Z', revoked: false }
const older = { peer: 'spiffe://suite.test/runner/main/r-1', issued: '2026-11-20T10:00:00Z', notAfter: '2026-12-20T10:00:00Z', revoked: false }

describe('the certificate on the Servers page', () => {
  it('says when the newest suite certificate ends and when it was issued', () => {
    expect(certificateLine({ notAfter: newest.notAfter, renewed: newest.issued, issued: [newest, older], warning: null }))
      .toBe('Suite certificate ends 2027-01-09, issued 2026-12-10')
    expect(certificateLine(null)).toBeNull()
    expect(certificateLine({ notAfter: null, renewed: null, issued: [], warning: null })).toBeNull()
  })

  it('lists the certificates issued to the server that have not ended, newest first', () => {
    expect(issuedCertificates({ notAfter: null, renewed: null, issued: [newest, { ...older, revoked: true }], warning: null }))
      .toEqual(['spiffe://suite.test/runner/main/r-1, ends 2027-01-09', 'spiffe://suite.test/runner/main/r-1, ends 2026-12-20 (revoked)'])
  })

  it("describes the certificate of the console's listener for people", () => {
    expect(ownCertificateLine({ present: true, not_after: '2027-01-05T08:00:00Z', days_left: 20, renew_before_days: 9 })).toContain('ends 2027-01-05')
    expect(ownCertificateLine({ present: false, renew_before_days: 9 })).toContain('no certificate')
  })
})
