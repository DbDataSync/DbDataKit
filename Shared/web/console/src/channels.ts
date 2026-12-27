import { ApiError, channelNameProblem, type ReleaseChannel, type ReleaseChannels } from '@dbdatakit/shell'

/** One row of the Channels form, as typed. */
export interface ChannelRow { name: string; production: boolean; readsFrom: string }

/** The form's rows for the list the console holds. */
export const channelRows = (list: ReleaseChannels | undefined): ChannelRow[] =>
  (list?.channels ?? []).map((c) => ({ name: c.name, production: c.production, readsFrom: c.production ? '' : (c.reads_from ?? '') }))

/** The production channels the rows name, in their order: what a channel that is not production may read from. */
export const productionNames = (rows: ChannelRow[]): string[] => rows.filter((r) => r.production && r.name.trim() !== '').map((r) => r.name.trim())

/**
 * Why the rows cannot be saved, in the console's words, or null when they may be sent; the console checks every rule again (and that no Runner group serves a channel the
 * list leaves out). Design: docs/publishing.md#the-channels-list
 */
export function channelsProblem(rows: ChannelRow[]): string | null {
  if (rows.length === 0) return 'The list names at least one channel.'
  const seen = new Set<string>()
  for (const row of rows) {
    const name = row.name.trim()
    const bad = channelNameProblem(name)
    if (bad) return bad
    if (seen.has(name)) return `The channel '${name}' is listed twice.`
    seen.add(name)
  }
  const production = productionNames(rows)
  if (production.length === 0) return 'Mark at least one channel as production: every rule that keeps work away from production reads the mark.'
  for (const row of rows.filter((r) => !r.production)) {
    const from = row.readsFrom.trim()
    if (from === '' && production.length > 1) return `Choose the production channel '${row.name.trim()}' reads from: the list has several (${production.join(', ')}).`
    if (from !== '' && !production.includes(from)) return `'${row.name.trim()}' reads from '${from}', which is not a production channel of the list.`
  }
  return null
}

/** The body of the save: each channel, a non-production one with the production channel it reads from (left out when the list has one production channel). */
export const channelsBody = (rows: ChannelRow[]): ReleaseChannel[] =>
  rows.map((r) => ({ name: r.name.trim(), production: r.production, reads_from: r.production || r.readsFrom.trim() === '' ? null : r.readsFrom.trim() }))

/** The code of the console's refusal of a save that leaves out a channel: its message says what stays stored under the name, and the save goes on once the person confirms. */
export const CONFIRM_LEAVING = 'confirm'

/** The console's warning when the save was refused until the person confirms leaving out a channel; null for any other answer. */
export function leavingWarning(failure: unknown): string | null {
  if (!(failure instanceof ApiError) || failure.status !== 409) return null
  const body = failure.body as { code?: unknown; error?: unknown } | null | undefined
  return body?.code === CONFIRM_LEAVING && typeof body.error === 'string' ? body.error : null
}
