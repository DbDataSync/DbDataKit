import type { CertificateSummary } from './api'

/** What the console's `GET /api/v1/certificate` says about its own certificate, with how its own renewal stands. */
export interface OwnCertificate {
  present: boolean
  not_after?: string
  days_left?: number
  renew_before_days: number
  fingerprint?: string
  checked?: string | null
  problem?: string | null
}

const day = (iso: string) => iso.slice(0, 10)

/** One line about a server's certificate for the Servers page: when it ends and when the console last renewed it; null when the console knows neither. */
export function certificateLine(certificate: CertificateSummary | null | undefined): string | null {
  if (!certificate) return null
  const parts: string[] = []
  if (certificate.notAfter) parts.push(`Certificate ends ${day(certificate.notAfter)}`)
  parts.push(certificate.renewed ? `renewed ${day(certificate.renewed)}` : 'not renewed by this console yet')
  return certificate.notAfter ? parts.join(', ') : null
}

/** The fingerprints the console accepts from a server, the one it presents first, each shortened to its first 16 digits. */
export function listedFingerprints(certificate: CertificateSummary | null | undefined): string[] {
  if (!certificate) return []
  return [...certificate.trusted].sort((a, b) => Number(b.current) - Number(a.current))
    .map((c) => `${c.fingerprint.slice(0, 16)}…${c.current ? ' (presented)' : ''}${c.expires ? `, ends ${day(c.expires)}` : ''}`)
}

/** The console's own certificate in a sentence, and a warning when it is inside its window and the last renewal did not finish. */
export function ownCertificateLine(own: OwnCertificate): { text: string; warning: string | null } {
  if (!own.present || !own.not_after) return { text: 'This console presents no certificate it can describe.', warning: null }
  const text = `This console's certificate ends ${day(own.not_after)}. The console renews it in the ${own.renew_before_days} days before that, after each server has listed the new one.`
  const inWindow = own.days_left !== undefined && own.days_left <= own.renew_before_days
  return { text, warning: inWindow && own.problem ? `It has not been renewed yet: ${own.problem}` : null }
}
