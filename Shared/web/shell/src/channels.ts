import { useQuery } from '@tanstack/react-query'
import { put, request } from './api/http'

// The install's channels list, as the console holds it (`channels.yaml`, format channels/1; `ReleaseChannelList` in DbDataKit.Dialect.Abstractions).
// Whether a channel is production is a setting of the list, never its name: every screen that treats production differently (a warning, a disabled
// choice, the default channel) asks `isProduction(channels, name)` with the list `useReleaseChannels()` gives, which the console answers at /api/channels.
// Design: docs/publishing.md#the-channels-list

/** The channel a publish or a read that names no channel goes to, and the production channel of a new install. Not a test of production: use `isProduction`. */
export const PRODUCTION = 'prod'

/** The release channel a screen picks for trying work when there is none to choose from. */
export const DEV = 'dev'

/** What a channel's name may be, in the words the servers refuse one with (`ReleaseChannelNames.ChannelNameRuleText`). */
export const CHANNEL_NAME_RULE_TEXT = "1 to 64 lowercase letters, digits, '-' or '_', starting with a letter or digit"

/** Why `name` is not a channel name, in the servers' words, or null when it is one (`ReleaseChannelNames.ChannelNameProblem`). */
export const channelNameProblem = (name: string): string | null =>
  /^[a-z0-9][a-z0-9_-]{0,63}$/.test(name) ? null : `'${name}' is not a channel name: use ${CHANNEL_NAME_RULE_TEXT}.`

/** One channel of the list. */
export interface ReleaseChannel {
  name: string
  production: boolean
  /** For a channel that is not production, the production channel its read slots fall back to. */
  reads_from: string | null
}

/** The list as `GET /api/channels` answers it. */
export interface ReleaseChannels {
  channels: ReleaseChannel[]
  /** `prod` when the list has it, else null: a call must then name its channel. */
  channel_when_none_named: string | null
  /** True when the console holds no channels.yaml and the list is a new install's. */
  is_default: boolean
  /** Why channels.yaml does not read; the list is then a new install's. */
  problem: string | null
}

/**
 * Whether `channel` is a production channel of `channels`. While the list has not arrived (`channels` is undefined), the answer is that of a new install's
 * list, whose one production channel is PRODUCTION; the servers decide by the list itself, so a screen's warning is the only thing that may be late.
 */
export const isProduction = (channels: ReleaseChannels | undefined, channel: string | null | undefined): boolean =>
  channel != null && (channels ? channels.channels.some((c) => c.name === channel && c.production) : channel === PRODUCTION)

/** The production channels of the list, in its order. */
export const productionChannels = (channels: ReleaseChannels | undefined): string[] =>
  channels ? channels.channels.filter((c) => c.production).map((c) => c.name) : [PRODUCTION]

/** The production channel a channel reads from: itself for a production channel, null for a channel the list does not name. */
export const readsFrom = (channels: ReleaseChannels | undefined, channel: string): string | null => {
  if (!channels) return channel === PRODUCTION ? channel : PRODUCTION
  const found = channels.channels.find((c) => c.name === channel)
  return found ? (found.production ? found.name : found.reads_from) : null
}

/** Where the screens list a channel: the production channels first, then the others, each in the list's order, then a channel the list does not name. */
export const channelOrder = (channels: ReleaseChannels | undefined, channel: string): number => {
  const all = channels?.channels ?? []
  const at = all.findIndex((c) => c.name === channel)
  if (at < 0) return channels ? 2 * all.length : channel === PRODUCTION ? 0 : 1
  return (all[at].production ? 0 : all.length) + at
}

/** Sorts channel names the way every screen lists them (`channelOrder`, then by name). */
export const sortChannels = (channels: ReleaseChannels | undefined, names: string[]): string[] =>
  [...names].sort((a, b) => channelOrder(channels, a) - channelOrder(channels, b) || (a < b ? -1 : a > b ? 1 : 0))

export const channelsApi = {
  get: () => request<ReleaseChannels>('/api/channels'),
  /** Saves the list; `confirmLeaving` goes on with a save that leaves out a channel, which the console otherwise refuses with its warning. */
  set: (channels: ReleaseChannel[], confirmLeaving = false) => put<ReleaseChannels>('/api/channels', { channels, confirm_leaving: confirmLeaving }),
}

export const releaseChannelsKey = ['release-channels'] as const

/** The install's channels list, from the console (the same answer on every server's screens); undefined until it arrives. */
export function useReleaseChannels(): ReleaseChannels | undefined {
  return useQuery({ queryKey: releaseChannelsKey, queryFn: channelsApi.get, staleTime: 60_000, retry: false }).data
}
