import { ApiError, CHANNEL_KINDS, channelNameProblem, request, type ChannelKind, type ReleaseChannel, type ReleaseChannels } from '@dbdatakit/shell'
import { DEFINITION_KIND } from '@dbdatakit/shell'

/**
 * One row of the Channels form, as typed: the channel's name, its kind and the channels whose data it may read. `held` marks a channel of the list the console holds,
 * whose name the form does not let the person change: a channel can't be renamed.
 */
export interface ChannelRow { name: string; kind: ChannelKind; mayRead: string[]; held?: boolean }

/** The form's rows for the lifecycle the console holds; while the file does not read, the rows are a new install's list and every name can be changed. */
export const channelRows = (list: ReleaseChannels | undefined): ChannelRow[] =>
  (list?.channels ?? []).map((c) => ({ name: c.name, kind: c.kind, mayRead: [...c.may_read], ...(list?.problem ? {} : { held: true }) }))

/** The channels of kind production the rows name, in their order. */
export const productionNames = (rows: ChannelRow[]): string[] => rows.filter((r) => r.kind === 'production' && r.name.trim() !== '').map((r) => r.name.trim())

/** The rows with the name of row `i`, a channel not yet saved, typed as `name`, and every other row's `may_read` following the name. */
export function renameChannel(rows: ChannelRow[], i: number, name: string): ChannelRow[] {
  const old = rows[i]?.name
  return rows.map((r, j) => (j === i ? { ...r, name } : { ...r, mayRead: r.mayRead.map((m) => (m === old && old !== '' ? name : m)) }))
}

/** The rows without row `i`, and no other row's `may_read` naming it. */
export function removeChannel(rows: ChannelRow[], i: number): ChannelRow[] {
  const gone = rows[i]?.name
  return rows.filter((_, j) => j !== i).map((r) => ({ ...r, mayRead: r.mayRead.filter((m) => m !== gone) }))
}

/**
 * Why the rows cannot be saved, in the console's words, or null when they may be sent; the console checks every rule again (and that no Runner group serves a channel the
 * list leaves out). Design: docs/publishing.md#the-lifecycle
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
    if (!CHANNEL_KINDS.includes(row.kind)) return `Choose the kind of '${name}': ${CHANNEL_KINDS.join(', ')}.`
  }
  if (productionNames(rows).length === 0) return 'Give at least one channel the kind production: every rule that keeps work away from production reads the kind.'
  for (const row of rows) {
    const bad = row.mayRead.find((m) => !seen.has(m) || m === row.name.trim())
    if (bad !== undefined) return `'${row.name.trim()}' may read '${bad}', which is not another channel of the list.`
  }
  return null
}

/**
 * Why the rows cannot be saved as one change of the list the console holds, or null: a save that leaves out a channel and adds another is a rename, and the console
 * refuses it (code `rename`) with the same steps. Nothing is refused while the console's file does not read. Design: docs/publishing.md#the-lifecycle
 */
export function renameProblem(list: ReleaseChannels | undefined, rows: ChannelRow[]): string | null {
  if (!list || list.problem) return null
  const before = list.channels.map((c) => c.name)
  const after = rows.map((r) => r.name.trim())
  const leaving = before.filter((n) => !after.includes(n))
  const adding = after.filter((n) => n !== '' && !before.includes(n))
  if (leaving.length === 0 || adding.length === 0) return null
  const [old, added] = [leaving[0], adding[0]]
  return `A channel can't be renamed. To put '${added}' in place of '${old}': save the list with '${added}' added; save it again without '${old}'; `
    + `then move each item left under '${old}' to '${added}' with Move under "Left under channels off the list".`
}

/** The body of the save: each channel with its kind and the channels it may read. */
export const channelsBody = (rows: ChannelRow[]): ReleaseChannel[] =>
  rows.map((r) => ({ name: r.name.trim(), kind: r.kind, may_read: [...r.mayRead] }))

/** The code of the console's refusal of a save that leaves out a channel: its message says what stays stored under the name, and the save goes on once the person confirms. */
export const CONFIRM_LEAVING = 'confirm'

/** The console's warning when the save was refused until the person confirms leaving out a channel; null for any other answer. */
export function leavingWarning(failure: unknown): string | null {
  if (!(failure instanceof ApiError) || failure.status !== 409) return null
  const body = failure.body as { code?: unknown; error?: unknown } | null | undefined
  return body?.code === CONFIRM_LEAVING && typeof body.error === 'string' ? body.error : null
}

/** One thing kept under a channel the channels list does not hold, as `channel-orphan list` gives it. Design: docs/publishing.md#what-is-left-under-a-channel-off-the-list */
export interface ChannelOrphan {
  /** A Gateway's or Runner's instance id, or `console` for the console's bindings.yml. */
  server: string
  server_name: string
  /** The lifecycle the channel is of (an install has one, `default`). */
  lifecycle?: string
  channel: string
  /** version, binding, app-instance, runner-channel or console-binding. */
  what: string
  kind: string | null
  name: string
  slot: string | null
  detail: string
}

/** What is left under channels off the list, and each server that could not be asked. */
export interface ChannelOrphans {
  items: ChannelOrphan[]
  not_read: { server: string; server_name: string; problem: string }[]
}

/** The channel an item is kept under, named by its lifecycle and its name (`default / test`). */
export const orphanChannel = (item: ChannelOrphan): string => (item.lifecycle ? `${item.lifecycle} / ${item.channel}` : item.channel)

/** The words the list shows for what an item is. */
export function orphanLabel(item: ChannelOrphan): string {
  switch (item.what) {
    case 'version': return `${item.kind} ${item.name}`
    case 'binding': return `binding of ${item.slot} (${item.kind} ${item.name})`
    case 'app-instance': return `app instance ${item.name}`
    case 'runner-channel': return 'a channel the group serves'
    case 'console-binding': return `${item.kind} binding ${item.name}`
    default: return `${item.what} ${item.name}`
  }
}

const orphanBody = (item: ChannelOrphan, to?: string, confirmPreflight?: boolean, confirmEvaluation?: boolean) =>
  JSON.stringify({
    server: item.server, ...(item.lifecycle ? { lifecycle: item.lifecycle } : {}), channel: item.channel, what: item.what, name: item.name, kind: item.kind, slot: item.slot, ...(to ? { to } : {}), ...(confirmPreflight ? { confirm_preflight: true } : {}),
    ...(confirmEvaluation ? { confirm_evaluation: true } : {}),
  })

/** What a move or a removal did, and for a move into a production channel the warning naming the channel, the server and the item. */
export interface ChannelOrphanDone { done: string; warning?: string | null }

/** The words a move or a removal shows: the warning first, when there is one. */
export const orphanDoneText = (answer: ChannelOrphanDone): string => (answer.warning ? `${answer.warning} ${answer.done}` : answer.done)

/**
 * The warning shown before a move into a production channel, naming the channel, the server and what goes there; null for any other channel. The server's answer carries its own words too.
 * Design: docs/publishing.md#what-is-left-under-a-channel-off-the-list
 */
export function orphanProductionWarning(item: ChannelOrphan, to: string, production: string[]): string | null {
  if (!production.includes(to)) return null
  return `'${to}' is a production channel: moving ${orphanLabel(item)} on ${item.server_name} puts it in production.${item.what === 'version' && item.kind === DEFINITION_KIND.integration ? ' A package that declares a preflight is staged, checked by it and then activated.' : ''}`
}

/** The code of a move refused because the preflight found errors; moving again with the confirmation activates it. */
export const PREFLIGHT_CODE = 'preflight'

/** The code of a move of an agent held because its evaluation is below the new channel's minimum, or missing; moving again with the confirmation moves it. */
export const EVALUATION_CODE = 'evaluation'

const confirmable = (failure: unknown, code: string): string | null => {
  if (!(failure instanceof ApiError) || failure.status !== 409) return null
  const body = failure.body as { code?: unknown; error?: unknown } | null | undefined
  return body?.code === code && typeof body.error === 'string' ? body.error : null
}

/** The refusal of a move whose preflight found errors, which the person may confirm; null for any other failure. */
export const preflightRefusal = (failure: unknown): string | null => confirmable(failure, PREFLIGHT_CODE)

/** The warning of a move of an agent whose evaluation is below the minimum or missing, which the person may confirm; null for any other failure. */
export const evaluationWarning = (failure: unknown): string | null => confirmable(failure, EVALUATION_CODE)

export const channelOrphansKey = ['channel-orphans'] as const

export const channelOrphansApi = {
  list: () => request<ChannelOrphans>('/api/channels/orphans'),
  move: (item: ChannelOrphan, to: string, confirmPreflight = false, confirmEvaluation = false) =>
    request<ChannelOrphanDone>('/api/channels/orphans/move', { method: 'POST', body: orphanBody(item, to, confirmPreflight, confirmEvaluation) }),
  remove: (item: ChannelOrphan) => request<ChannelOrphanDone>('/api/channels/orphans/remove', { method: 'POST', body: orphanBody(item) }),
}
