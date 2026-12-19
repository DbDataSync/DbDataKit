import type { DefinitionSummary, RunRecord, VersionIsolation } from './api'

/** What a run's page says about how it ran: the label, then who allowed it and when or why. Empty for a run recorded before runs were labelled. */
export function runIsolationText(run: Pick<RunRecord, 'isolation_label' | 'isolation_note'>): string {
  if (!run.isolation_label) return ''
  return run.isolation_note ? `${run.isolation_label}: ${run.isolation_note}` : run.isolation_label
}

/** What the Packages screen says about how a version runs: in which channels it was allowed, by whom and when, and which tasks keep it waiting. */
export function versionIsolationText(isolation: VersionIsolation | null | undefined): string {
  if (!isolation) return ''
  const allowed = (isolation.allowed_in ?? []).map((a) => `in ${a.channel} by ${a.allowed_by} on ${a.allowed_at.slice(0, 10)}`)
  const parts = [isolation.label]
  if (isolation.runs_as === 'waiting' && isolation.tasks_not_hosted?.length) parts[0] += ` (not written for hosted connections: ${isolation.tasks_not_hosted.join(', ')})`
  if (allowed.length > 0) parts.push(`allowed ${allowed.join(', ')}`)
  return parts.join('; ')
}

/** The line of the package list that names the versions whose runs are refused until an administrator allows them; null when none waits. */
export function waitingText(summary: Pick<DefinitionSummary, 'waiting_versions'>): string | null {
  const waiting = summary.waiting_versions ?? []
  return waiting.length === 0 ? null : `Waiting for an administrator to allow unsandboxed: ${waiting.map((v) => `v${v}`).join(', ')}`
}

/** The body of `PUT /api/v1/run-without-sandbox` that allows one version to run unsandboxed in one channel, confirmed. */
export function allowBody(name: string, channel: string, version: number, note?: string): { package: string; channel: string; version: number; confirm: true; note?: string } {
  return { package: name, channel, version, confirm: true, ...(note ? { note } : {}) }
}

/** The body that takes back the allowance of a version in a channel: its next run there waits for an administrator again. */
export function takeBackBody(name: string, channel: string, version: number): { package: string; channel: string; version: number; revoke: true } {
  return { package: name, channel, version, revoke: true }
}
