import type { CertificateSummary } from './api'

/** What the console's `GET /api/v1/certificate` says about the certificate of its listener for people. */
export interface OwnCertificate {
  present: boolean
  not_after?: string
  days_left?: number
  renew_before_days: number
  fingerprint?: string
}

const day = (iso: string) => iso.slice(0, 10)

/** One line about a server's suite certificate for the Servers page: when it ends and when it was issued; null when the console issued none that has not ended. */
export function certificateLine(certificate: CertificateSummary | null | undefined): string | null {
  if (!certificate?.notAfter) return null
  return `Suite certificate ends ${day(certificate.notAfter)}${certificate.renewed ? `, issued ${day(certificate.renewed)}` : ''}`
}

/** The suite certificates the console issued to a server that have not ended, newest first, each with its name and end. */
export function issuedCertificates(certificate: CertificateSummary | null | undefined): string[] {
  if (!certificate) return []
  return certificate.issued.map((c) => `${c.peer}, ends ${day(c.notAfter)}${c.revoked ? ' (revoked)' : ''}`)
}

/** The certificate of the console's listener for people in a sentence. */
export function ownCertificateLine(own: OwnCertificate): string {
  if (!own.present || !own.not_after) return 'This console presents no certificate it can describe.'
  return `The certificate people reach this console with ends ${day(own.not_after)}; the console renews it itself in the ${own.renew_before_days} days before that.`
}
