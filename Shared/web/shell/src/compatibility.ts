// The compatibility check of a move: a publish, an activation, a switch or a rollback that removes or retypes a column another node reads is held with a warning until the person confirms it.
// Design: docs/lineage.md#the-compatibility-check
import { ApiError } from './api/http'

/** The code of a move held by the compatibility check; the same call again with `confirm_compatibility: true` goes ahead. */
export const COMPATIBILITY_CODE = 'compatibility'

/** One reader a move breaks, as the Runner and the console answer it. */
export interface CompatibilityFinding {
  reader: string
  project: string
  kind: string
  name: string
  table: string
  column: string
  change: 'removed' | 'retyped'
  type_before?: string | null
  type_after?: string | null
  whole_table?: boolean
  /** The finding in words. */
  text: string
}

/**
 * What a held move answered: the warning in words, each reader it breaks, the saved dashboards, reports and queries it breaks (counted per member, in words; a Gateway answers them for a change to a model it serves), and
 * what could not be checked (a Gateway group that did not answer).
 */
export interface CompatibilityHold { message: string; findings: CompatibilityFinding[]; saved: string[]; notChecked: string[] }

/** The warning of a move the compatibility check held, or null for any other failure. */
export function compatibilityHold(failure: unknown): CompatibilityHold | null {
  if (!(failure instanceof ApiError) || typeof failure.body !== 'object' || failure.body === null) return null
  const body = failure.body as { code?: unknown; error?: unknown; findings?: unknown; not_checked?: unknown; saved_readers?: unknown }
  if (body.code !== COMPATIBILITY_CODE) return null
  return {
    message: typeof body.error === 'string' ? body.error : failure.message,
    findings: Array.isArray(body.findings) ? (body.findings as CompatibilityFinding[]) : [],
    saved: Array.isArray(body.saved_readers) ? body.saved_readers.map((s) => (s as { text?: unknown })?.text).filter((t): t is string => typeof t === 'string') : [],
    notChecked: Array.isArray(body.not_checked) ? body.not_checked.filter((n): n is string => typeof n === 'string') : [],
  }
}
