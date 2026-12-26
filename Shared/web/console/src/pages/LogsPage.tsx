import { useState } from 'react'
import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useSearchParams } from 'react-router-dom'
import { ErrorBanner, FailureDetail, type FailureDetailRecord } from '@dbdatakit/shell'
import { consoleApi } from '../api'
import { ConsoleShell } from '../ConsoleShell'
import {
  CONSOLE_LOG, FROM_CHOICES, LEVEL_FOR, LEVELS, logServices, logsApi, nextBefore, noLogFilter, searchInput,
  type LastingLogSet, type LastingLogSettings, type LogEntry, type LogFilter, type LogFound, type LogLevels, type LogLevelSet,
} from '../logs'

const columns = '1.4fr 0.8fr 2fr 4fr'
const when = (iso: string) => new Date(iso).toLocaleString()
const until = (iso: string) => new Date(iso).toLocaleTimeString()

export interface LogsViewProps {
  services: { id: string; name: string; reachable: boolean }[]
  service: string
  /** The filter as the person is writing it; it is searched when they press Search. */
  filter: LogFilter
  /** What the last search found (its total and counts), null before the first. */
  found: LogFound | null
  /** The entries of every page read so far. */
  entries: LogEntry[]
  loading: boolean
  error: unknown
  hasMore: boolean
  loadingMore: boolean
  /** The entry whose exception and failure are open. */
  open: number | null
  levels: LogLevels | null
  levelsError: unknown
  /** The level the person is about to set. */
  raise: LogLevelSet
  raising: boolean
  /** The lasting level and days the console's configuration repository holds for the service, null while not read. */
  lasting: LastingLogSettings | null
  /** The lasting level and days the person is about to keep. */
  keep: LastingLogSet
  keeping: boolean
  onService: (id: string) => void
  onFilter: (filter: LogFilter) => void
  onSearch: () => void
  onMore: () => void
  onOpen: (id: number | null) => void
  onRaise: (raise: LogLevelSet) => void
  onSetLevel: () => void
  onClearLevel: (category: string | null) => void
  onKeepChange: (keep: LastingLogSet) => void
  onKeep: () => void
  /** What reads a failure's detail on the chosen service, for an entry that writes one. */
  loadFailure?: (id: string) => Promise<FailureDetailRecord>
}

/** The levels of the chosen service: the lasting level and days with the form that keeps others, and the form that sets a level for a time. */
function LevelsCard({ levels, levelsError, raise, raising, onRaise, onSetLevel, onClearLevel, lasting, keep, keeping, onKeepChange, onKeep }: Pick<LogsViewProps, 'levels' | 'levelsError' | 'raise' | 'raising' | 'onRaise' | 'onSetLevel' | 'onClearLevel' | 'lasting' | 'keep' | 'keeping' | 'onKeepChange' | 'onKeep'>) {
  const set = (patch: Partial<LogLevelSet>) => onRaise({ ...raise, ...patch })
  const kept = (patch: Partial<LastingLogSet>) => onKeepChange({ ...keep, ...patch })
  return (
    <div className="card" data-testid="logs-levels" style={{ marginBottom: 12 }}>
      <div className="card-body">
        <ErrorBanner error={levelsError} />
        {levels && (
          <div className="hint" data-testid="logs-levels-file">
            The service writes <b>{levels.level}</b> and up when no level is set for a time; the framework&apos;s loggers ({levels.framework.map((p) => `${p}*`).join(', ')}) from warning up, unless a level below names them.
          </div>
        )}
        {lasting && (
          <div className="hint" data-testid="logs-lasting">
            The console&apos;s configuration keeps <b>{lasting.level}</b> and up for <b>{lasting.keepDays}</b> days, in <span className="mono">{lasting.file}</span>.
            {levels && levels.level !== lasting.level && ' The service takes it when its copy of its configuration arrives.'}
          </div>
        )}
        <div className="row" style={{ gap: 12, flexWrap: 'wrap', marginTop: 8 }}>
          <label>Keep <select value={keep.level} onChange={(e) => kept({ level: e.target.value })} data-testid="logs-keep-level">
            {LEVELS.map((l) => <option key={l} value={l}>{l}</option>)}
          </select> and up</label>
          <label>for <input type="number" min={1} max={3650} value={keep.keep_days} onChange={(e) => kept({ keep_days: Number(e.target.value) })} data-testid="logs-keep-days" style={{ width: 80 }} /> days</label>
          <button type="button" className="btn" disabled={keeping} onClick={onKeep} data-testid="logs-keep-go">Keep</button>
        </div>
        {levels?.set.map((l) => (
          <div key={l.category ?? ''} className="row" style={{ gap: 12 }} data-testid="logs-level-row" data-category={l.category ?? ''}>
            <span className="mono">{l.category ?? 'The whole service'}</span>
            <span data-testid="logs-level-value">{l.level}</span>
            <span className="hint" title={l.until}>until {until(l.until)}, set by {l.by}</span>
            <button type="button" className="btn" disabled={raising} onClick={() => onClearLevel(l.category)} data-testid="logs-level-end">End now</button>
          </div>
        ))}
        <div className="row" style={{ gap: 12, flexWrap: 'wrap', marginTop: 8 }}>
          <label>Write <select value={raise.level} onChange={(e) => set({ level: e.target.value })} data-testid="logs-set-level">
            {LEVELS.map((l) => <option key={l} value={l}>{l}</option>)}
          </select> and up</label>
          <label>for the logger <input value={raise.category ?? ''} placeholder="the whole service" onChange={(e) => set({ category: e.target.value })} data-testid="logs-set-category" /></label>
          <label>for <select value={raise.for} onChange={(e) => set({ for: e.target.value })} data-testid="logs-set-for">
            {LEVEL_FOR.map((f) => <option key={f.value} value={f.value}>{f.label}</option>)}
          </select></label>
          <button type="button" className="btn primary" disabled={raising} onClick={onSetLevel} data-testid="logs-set-go">Set the level</button>
        </div>
        <div className="hint">A level set for a time ends when its time ends or the service restarts, and the kept level is back. Keep commits the level and the days in your name; each instance of the service takes them without a restart.</div>
      </div>
    </div>
  )
}

/** The page without its data fetching, so it can be rendered and pressed in a test. */
export function LogsView(props: LogsViewProps) {
  const { services, service, filter, found, entries, loading, error, hasMore, loadingMore, open, onService, onFilter, onSearch, onMore, onOpen, loadFailure } = props
  const set = (patch: Partial<LogFilter>) => onFilter({ ...filter, ...patch })
  const chosen = services.find((s) => s.id === service)
  return (
    <div className="pane" data-testid="logs-page">
      <div className="page-head">
        <h1 className="page-title">Logs</h1>
        <span className="page-note">What each service wrote to its log, with the whole exception of each failure, redacted. Find a failure by the id a person was shown, or raise the level for a while as they repeat what failed.</span>
      </div>
      <div className="row" style={{ gap: 12, marginBottom: 12 }}>
        <label>Service <select value={service} onChange={(e) => onService(e.target.value)} data-testid="logs-service">
          {services.map((s) => <option key={s.id} value={s.id}>{s.reachable ? s.name : `${s.name} (not answering)`}</option>)}
        </select></label>
      </div>
      {chosen && !chosen.reachable && <div className="hint" data-testid="logs-unreachable">{chosen.name} is not answering: its log is read when it answers again.</div>}
      <LevelsCard {...props} />
      <form className="row" style={{ gap: 12, flexWrap: 'wrap', marginBottom: 12 }} data-testid="logs-filter" onSubmit={(e) => { e.preventDefault(); onSearch() }}>
        <label>Failure <input value={filter.failure} placeholder="7f3a2c... or the words with it" onChange={(e) => set({ failure: e.target.value })} data-testid="logs-failure" /></label>
        <label>From <select value={FROM_CHOICES.some((c) => c.value === filter.from) ? filter.from : 'other'} onChange={(e) => set({ from: e.target.value === 'other' ? filter.from : e.target.value })} data-testid="logs-from" disabled={!!filter.failure.trim()}>
          {FROM_CHOICES.map((c) => <option key={c.value} value={c.value}>{c.label}</option>)}
          {!FROM_CHOICES.some((c) => c.value === filter.from) && <option value="other">{filter.from}</option>}
        </select></label>
        <label>Level <select value={filter.level} onChange={(e) => set({ level: e.target.value })} data-testid="logs-level">
          <option value="">any</option>
          {LEVELS.map((l) => <option key={l} value={l}>{l} and up</option>)}
        </select></label>
        <label>Logger <input value={filter.category} placeholder="DbDataRunner.Engine" onChange={(e) => set({ category: e.target.value })} data-testid="logs-category" /></label>
        <label>Text <input value={filter.text} onChange={(e) => set({ text: e.target.value })} data-testid="logs-text" /></label>
        <label>Sort <select value={filter.sort} onChange={(e) => set({ sort: e.target.value as LogFilter['sort'] })} data-testid="logs-sort">
          <option value="newest">newest first</option>
          <option value="oldest">oldest first</option>
          <option value="level">highest level first</option>
        </select></label>
        <label>Count by <select value={filter.countBy} onChange={(e) => set({ countBy: e.target.value as LogFilter['countBy'] })} data-testid="logs-count-by">
          <option value="">nothing</option>
          <option value="level">level</option>
          <option value="category">logger</option>
          <option value="hour">hour</option>
        </select></label>
        <button type="submit" className="btn primary" data-testid="logs-search">Search</button>
        {JSON.stringify(filter) !== JSON.stringify(noLogFilter) && <button type="button" className="btn" onClick={() => onFilter(noLogFilter)} data-testid="logs-clear">Clear the filter</button>}
      </form>
      <ErrorBanner error={error} />
      {loading && <div className="hint" data-testid="logs-loading">Reading the log…</div>}
      {found && (
        <div className="row" style={{ gap: 16, marginBottom: 8 }} data-testid="logs-counts">
          <span data-testid="logs-total">{found.total === 1 ? '1 entry' : `${found.total} entries`}</span>
          {found.counts.map((c) => <span key={c.key} className="hint" data-testid={`logs-count-${c.key}`}>{c.key}: {c.count}</span>)}
        </div>
      )}
      {found && entries.length === 0 && !loading && <div className="empty" data-testid="logs-none">No entry matches the search.</div>}
      {entries.length > 0 && (
        <div className="card flush" role="table" aria-label="Log" data-testid="logs-rows">
          <div className="grid-head" role="row" style={{ gridTemplateColumns: columns, gap: 14 }}><span>When</span><span>Level</span><span>Logger</span><span>Message</span></div>
          {entries.map((e) => (
            <div key={e.id} role="row" data-testid="logs-entry" data-level={e.level} data-failure={e.failure ?? ''}>
              <div className="grid-row" style={{ gridTemplateColumns: columns, gap: 14 }}>
                <span title={e.at}>{when(e.at)}</span>
                <span data-testid="logs-entry-level">{e.level}</span>
                <span className="mono">{e.category}</span>
                <span>
                  {e.exception || e.failure
                    ? <button type="button" className="link" onClick={() => onOpen(open === e.id ? null : e.id)} data-testid="logs-entry-open">{e.message}</button>
                    : <span data-testid="logs-entry-message">{e.message}</span>}
                </span>
              </div>
              {open === e.id && (
                <div className="card-body" data-testid="logs-entry-detail">
                  {e.exception && <pre className="mono" style={{ whiteSpace: 'pre-wrap' }} data-testid="logs-entry-exception">{e.exception}</pre>}
                  {e.failure && loadFailure && <FailureDetail id={e.failure} load={loadFailure} />}
                </div>
              )}
            </div>
          ))}
        </div>
      )}
      {hasMore && <button type="button" className="btn" disabled={loadingMore} onClick={onMore} data-testid="logs-more" style={{ marginTop: 10 }}>{loadingMore ? 'Reading…' : 'Older entries'}</button>}
    </div>
  )
}

/**
 * The Logs screen (administrators): the log of this console or of a server it manages, searched by time, level, logger, failure id and text, sorted and
 * counted, each entry with its exception and its failure's detail; the level the service writes at, raised or lowered for a time; and the level and days its
 * log keeps for good, committed to the console's configuration repository. `?service=<id>&failure=<id>`
 * opens the entry of a failure.
 * Design: docs/error-handling.md#the-logs-screen
 */
export function LogsPage() {
  const [params, setParams] = useSearchParams()
  const service = params.get('service') ?? CONSOLE_LOG
  const fromLink = params.get('failure') ?? ''
  const [filter, setFilter] = useState<LogFilter>(fromLink ? { ...noLogFilter, failure: fromLink } : noLogFilter)
  const [searched, setSearched] = useState<LogFilter>(filter)
  const [open, setOpen] = useState<number | null>(null)
  const [raise, setRaise] = useState<LogLevelSet>({ level: 'debug', for: '10m', category: '' })
  const [keep, setKeep] = useState<LastingLogSet | null>(null)
  const client = useQueryClient()
  const instances = useQuery({ queryKey: ['instances'], queryFn: consoleApi.instances.list, retry: false })
  const services = logServices(instances.data ?? [])
  const reachable = services.find((s) => s.id === service)?.reachable ?? true

  const search = useInfiniteQuery({
    queryKey: ['logs', service, searched],
    queryFn: ({ pageParam }) => logsApi.search(service, searchInput(searched, pageParam)),
    initialPageParam: null as number | null,
    getNextPageParam: (last, pages) => nextBefore(last, pages.reduce((n, p) => n + p.entries.length, 0), searched.sort),
    enabled: reachable,
    retry: false,
  })
  const levels = useQuery({ queryKey: ['log-levels', service], queryFn: () => logsApi.levels(service), enabled: reachable, retry: false })
  const changed = (next: LogLevels) => client.setQueryData(['log-levels', service], next)
  const setLevel = useMutation({ mutationFn: () => logsApi.setLevel(service, { level: raise.level, for: raise.for, ...(raise.category?.trim() ? { category: raise.category.trim() } : {}) }), onSuccess: changed })
  const clearLevel = useMutation({ mutationFn: (category: string | null) => logsApi.clearLevel(service, category), onSuccess: changed })
  const lasting = useQuery({ queryKey: ['log-lasting', service], queryFn: () => logsApi.lasting(service), retry: false })
  const shownKeep: LastingLogSet = keep ?? (lasting.data ? { level: lasting.data.level, keep_days: lasting.data.keepDays } : { level: 'information', keep_days: 14 })
  const keepLevel = useMutation({
    mutationFn: () => logsApi.keep(service, shownKeep),
    onSuccess: (next) => { client.setQueryData(['log-lasting', service], next); setKeep(null); void client.invalidateQueries({ queryKey: ['log-levels', service] }) },
  })

  const pages = search.data?.pages ?? []
  const first = pages[0] ?? null
  return (
    <ConsoleShell crumbs={[{ label: 'Logs', heading: true }]}>
      <LogsView
        services={services} service={service} filter={filter}
        found={first} entries={pages.flatMap((p) => p.entries)}
        loading={search.isLoading} error={search.error} hasMore={search.hasNextPage} loadingMore={search.isFetchingNextPage}
        open={open} levels={levels.data ?? null} levelsError={levels.error ?? setLevel.error ?? clearLevel.error ?? lasting.error ?? keepLevel.error}
        raise={raise} raising={setLevel.isPending || clearLevel.isPending}
        lasting={lasting.data ?? null} keep={shownKeep} keeping={keepLevel.isPending}
        onKeepChange={setKeep} onKeep={() => keepLevel.mutate()}
        onService={(id) => { setOpen(null); setKeep(null); setParams(id === CONSOLE_LOG ? {} : { service: id }) }}
        onFilter={setFilter}
        onSearch={() => { setOpen(null); setSearched(filter) }}
        onMore={() => void search.fetchNextPage()}
        onOpen={setOpen}
        onRaise={setRaise}
        onSetLevel={() => setLevel.mutate()}
        onClearLevel={(category) => clearLevel.mutate(category)}
        loadFailure={(id) => logsApi.failure(service, id)}
      />
    </ConsoleShell>
  )
}
