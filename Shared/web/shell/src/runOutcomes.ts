// The outcomes of a Runner's run, as its API answers them (`RunOutcomeNames` in DbDataKit.Monitoring spells the same words). Every screen that shows
// or filters a run's outcome uses these, so a run of a Runner reads the same on the console's pages, the Runner's and the Workspace's.

export const RUNNING = 'running'
export const SUCCEEDED = 'succeeded'
export const COMPLETED_WITH_FAILURES = 'completed_with_failures'
export const FAILED = 'failed'
export const STOPPED = 'stopped'
export const INTERRUPTED = 'interrupted'

/** Every outcome, in the order the Runner lists them. */
export const RUN_OUTCOMES = [RUNNING, SUCCEEDED, COMPLETED_WITH_FAILURES, FAILED, STOPPED, INTERRUPTED] as const

export type RunOutcome = (typeof RUN_OUTCOMES)[number]

/** Whether a run ended in a way somebody should look at: failed, completed with failures, or interrupted. */
export const isBadOutcome = (outcome: string): boolean => outcome === FAILED || outcome === COMPLETED_WITH_FAILURES || outcome === INTERRUPTED

/** An outcome in words for a person: `completed_with_failures` is "Completed with failures". */
export function outcomeText(outcome: string): string {
  if (outcome === '') return ''
  const words = outcome.replaceAll('_', ' ')
  return words.charAt(0).toUpperCase() + words.slice(1)
}
