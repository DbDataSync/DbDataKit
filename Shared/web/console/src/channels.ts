import { channelNameProblem, type ReleaseChannel, type ReleaseChannels } from '@dbdatakit/shell'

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

/**
 * A warning, or null: the rows change which production channel comes first. A Gateway keeps its app instances in the list's first production channel, so after
 * the save it looks for them in the new one and their addresses answer 404 until the old one is first again. Design: docs/publishing.md#the-channels-list
 */
export function firstProductionWarning(held: ReleaseChannels | undefined, rows: ChannelRow[]): string | null {
  const before = held?.channels.find((c) => c.production)?.name
  const after = productionNames(rows)[0]
  if (!before || !after || before === after) return null
  return `Each Gateway keeps its app instances in the first production channel, ${before}. With ${after} first, a Gateway looks for them in ${after} and their addresses answer 404 until ${before} is first again.`
}
