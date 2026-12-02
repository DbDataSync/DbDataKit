import type { DefinitionSummary, RunRecord, VersionIsolation } from './api'

/** The setting an administrator chooses to let one version of author code run outside the sandbox. */
export const UNSANDBOXED_SETTING = 'unsandboxed'

/** What a run's page says about how it ran: the label, then who allowed it and when or why. Empty for a run recorded before runs were labelled. */
export function runIsolationText(run: Pick<RunRecord, 'isolation_label' | 'isolation_note'>): string {
  if (!run.isolation_label) return ''
  return run.isolation_note ? `${run.isolation_label}: ${run.isolation_note}` : run.isolation_label
}

/** What the Packages screen says about how a version runs. */
export function versionIsolationText(isolation: VersionIsolation | null | undefined): string {
  if (!isolation) return ''
  if (isolation.runs_as === 'unsandboxed' && isolation.allowed_by) return `${isolation.label}, allowed by ${isolation.allowed_by} on ${(isolation.allowed_at ?? '').slice(0, 10)}`
  if (isolation.runs_as === 'waiting' && isolation.tasks_not_hosted?.length) return `${isolation.label} (not written for hosted connections: ${isolation.tasks_not_hosted.join(', ')})`
  return isolation.label
}

/** The line of the package list that names the versions whose runs are refused until an administrator allows them; null when none waits. */
export function waitingText(summary: Pick<DefinitionSummary, 'waiting_versions'>): string | null {
  const waiting = summary.waiting_versions ?? []
  return waiting.length === 0 ? null : `Waiting for an administrator to allow unsandboxed: ${waiting.map((v) => `v${v}`).join(', ')}`
}

/** The body of `PUT /api/v1/posture-choices` that allows one version to run unsandboxed, confirmed. */
export function allowBody(name: string, version: number, note?: string): { setting: string; scope: string; confirm: true; note?: string } {
  return { setting: UNSANDBOXED_SETTING, scope: `${name}@${version}`, confirm: true, ...(note ? { note } : {}) }
}
