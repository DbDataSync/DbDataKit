import { failureIdOf, request, type FailureDetailRecord } from '@dbdatakit/shell'
import type { InstanceSummary } from './api'

/** What the Logs screen calls the console's own log, in place of a server's id (`LogsController.Console`). */
export const CONSOLE_LOG = 'console'

/** One entry of a service's log, as `log search` answers it: its texts are redacted, its exception whole. */
export interface LogEntry {
  id: number
  at: string
  level: string
  category: string
  event: string | null
  message: string
  exception: string | null
  /** The id of the failure the entry writes, which `failure show` reads. */
  failure: string | null
}

export interface LogCount { key: string; count: number }

/** What a search found: the entries (at most the limit), how many matched in all, and the counts asked for. */
export interface LogFound { entries: LogEntry[]; total: number; counts: LogCount[] }

/** The levels of a log, lowest first, as the operations name them. */
export const LEVELS = ['trace', 'debug', 'information', 'warning', 'error', 'critical'] as const

/** What the screen searches by; an empty field does not narrow. `from` and `to` are an ISO time or how long ago (`30m`, `1h`, `2d`). */
export interface LogFilter {
  from: string
  to: string
  level: string
  category: string
  /** A failure's id, or the words a person was shown with it: the id is read out of them. */
  failure: string
  text: string
  sort: 'newest' | 'oldest' | 'level'
  countBy: '' | 'level' | 'category' | 'hour'
}

/** The search the screen opens with: the last hour, newest first, counted by level. */
export const noLogFilter: LogFilter = { from: '1h', to: '', level: '', category: '', failure: '', text: '', sort: 'newest', countBy: 'level' }

/** The times the From list offers; any other text (an ISO time) is sent as it is. */
export const FROM_CHOICES = [
  { value: '15m', label: 'the last 15 minutes' },
  { value: '1h', label: 'the last hour' },
  { value: '24h', label: 'the last 24 hours' },
  { value: '7d', label: 'the last 7 days' },
  { value: '', label: 'everything kept' },
]

/** How long a level set from the screen lasts; the service takes 1 minute to 7 days. */
export const LEVEL_FOR = [
  { value: '10m', label: '10 minutes' },
  { value: '30m', label: '30 minutes' },
  { value: '1h', label: '1 hour' },
  { value: '4h', label: '4 hours' },
  { value: '1d', label: '1 day' },
  { value: '7d', label: '7 days' },
]

/** How many entries one read gives. */
export const PAGE = 100

/** The failure's id in what a person pasted: the id in "... (failure 7f3a...)", or the text itself. */
export const failureIdIn = (text: string): string => failureIdOf(text) ?? text.trim()

/**
 * The input of `log search` for a filter, and the page before the entry numbered `before`. A search by a failure's id is not bounded by time: the person
 * may have been told the id days ago, and the log keeps it for as long as it keeps the entry.
 */
export function searchInput(filter: LogFilter, before?: number | null): Record<string, unknown> {
  const failure = failureIdIn(filter.failure)
  const input: Record<string, unknown> = { sort: filter.sort, limit: PAGE }
  if (failure) input.failure = failure
  else {
    if (filter.from.trim()) input.from = filter.from.trim()
    if (filter.to.trim()) input.to = filter.to.trim()
  }
  if (filter.level) input.level = filter.level
  if (filter.category.trim()) input.category = filter.category.trim()
  if (filter.text) input.text = filter.text
  if (filter.countBy) input.count_by = filter.countBy
  if (before != null) input.before = before
  // a search with no filter at all reads the last hour; "everything kept" asks from the start
  if (!failure && !filter.from.trim() && !filter.to.trim()) input.from = '1970-01-01T00:00:00Z'
  return input
}

/** The id of the entry the next page starts below, when entries sorted newest first may go on; null otherwise. */
export function nextBefore(found: LogFound, read: number, sort: LogFilter['sort']): number | null {
  if (sort !== 'newest' || found.entries.length < PAGE || read >= found.total) return null
  return found.entries[found.entries.length - 1]!.id
}

/** A level set while a service runs, as `log-level show` answers it. */
export interface RunTimeLevel { category: string | null; level: string; since: string; until: string; by: string }

/** The levels a service writes its log at: its `logs:` section's, the framework loggers kept from warning up, and those set while it runs. */
export interface LogLevels { level: string; framework: string[]; set: RunTimeLevel[] }

/**
 * The lasting level and days of a service's log, as the console's configuration repository holds them: the `logs:` section of `file` (`servers/<id>/runner.yaml`,
 * `logs.yml` for the console). The service takes a change when its copy of its folder arrives.
 */
export interface LastingLogSettings { service: string; file: string; level: string; keepDays: number }

/** The body of a lasting level set from the screen. */
export interface LastingLogSet { level: string; keep_days: number }

/** The body of a level set from the screen: `log-level set`'s input. */
export interface LogLevelSet { level: string; for: string; category?: string }

/** The services whose log the screen reads: this console first, then each server it manages by name. */
export function logServices(instances: InstanceSummary[]): { id: string; name: string; reachable: boolean }[] {
  return [
    { id: CONSOLE_LOG, name: 'This console', reachable: true },
    ...[...instances].sort((a, b) => a.name.localeCompare(b.name)).map((i) => ({ id: i.id, name: i.name, reachable: i.reachable })),
  ]
}

const enc = encodeURIComponent
const at = (service: string) => `/api/logs/${enc(service)}`

/** The console's routes of the screen: each runs the service's own operation as the signed-in person (`LogsController`). */
export const logsApi = {
  search: (service: string, input: Record<string, unknown>) => request<LogFound>(`${at(service)}/search`, { method: 'POST', body: JSON.stringify(input) }),
  failure: (service: string, id: string) => request<FailureDetailRecord>(`${at(service)}/failures/${enc(id)}`),
  levels: (service: string) => request<LogLevels>(`${at(service)}/levels`),
  setLevel: (service: string, body: LogLevelSet) => request<LogLevels>(`${at(service)}/levels`, { method: 'POST', body: JSON.stringify(body) }),
  lasting: (service: string) => request<LastingLogSettings>(`${at(service)}/settings`),
  keep: (service: string, body: LastingLogSet) => request<LastingLogSettings>(`${at(service)}/settings`, { method: 'PUT', body: JSON.stringify(body) }),
  clearLevel: (service: string, category: string | null) =>
    request<LogLevels>(`${at(service)}/levels${category ? `?category=${enc(category)}` : ''}`, { method: 'DELETE' }),
}
