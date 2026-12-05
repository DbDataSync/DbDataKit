import { useQuery } from '@tanstack/react-query'
import { ErrorBanner, useIsAdmin } from '@dbdatakit/shell'
import { gatewayApi } from '../api'
import { GatewayShell } from '../GatewayShell'
import type { Overview } from '../types'

function Figure({ label, value, testId, warn }: { label: string; value: string | number; testId: string; warn?: boolean }) {
  return (
    <div className="card" style={{ minWidth: 150 }} data-testid={testId} data-warn={warn ? 'true' : undefined}>
      <div className="card-body"><div className="hint">{label}</div><div style={{ font: '600 22px var(--ui)' }}>{value}</div></div>
    </div>
  )
}

function duration(seconds: number) {
  if (seconds < 90) return `${seconds} s`
  if (seconds < 5400) return `${Math.round(seconds / 60)} min`
  return seconds < 172800 ? `${Math.round(seconds / 3600)} h` : `${Math.round(seconds / 86400)} days`
}

/** The line under the title: the version, how long it has been up and the addresses Flight SQL listens on. */
export function versionNote(o: Overview) {
  return `Version ${o.version}, up ${duration(o.uptime_seconds)}, serving Flight SQL on ${o.flightsql.listen.join(', ')}.`
}

/** One listener of the overview: what it serves, the addresses it listens on and, for the public listener, the names it answers for. */
export interface ListenerRow { key: string; label: string; listen: string[]; names?: string[] }

const MODULE_LISTENERS: [keyof Overview, string][] = [
  ['identity', 'Identity home'], ['apps', 'Apps'], ['store', 'Store'], ['views', 'Views'], ['rest', 'Feeds (REST)'], ['mcp', 'MCP'],
]

/** Every listener the Gateway reports, in a fixed order: public, Flight SQL, management, then each module that has a listener of its own. */
export function listeners(o: Overview): ListenerRow[] {
  const rows: ListenerRow[] = []
  if (o.public) {
    const names = o.public.hostNames.names.map((n) => {
      const marks = [n.name === o.public!.hostNames.signInHost ? 'sign-in host' : null, n.name === o.public!.hostNames.defaultAppHost ? 'default app host' : null].filter(Boolean)
      return marks.length ? `${n.name} (${marks.join(', ')})` : n.name
    })
    rows.push({ key: 'public', label: 'Public', listen: o.public.listen, names })
  }
  rows.push({ key: 'flightsql', label: 'Flight SQL', listen: o.flightsql.listen })
  if (o.management) rows.push({ key: 'management', label: 'Management', listen: o.management.listen })
  for (const [key, label] of MODULE_LISTENERS) {
    const own = o[key] as { listen: string[] } | undefined
    if (own?.listen?.length) rows.push({ key, label, listen: own.listen })
  }
  return rows
}

/** What this gateway is, how long it has been up, how busy and how troubled it is, and what it last told the feed. */
export function OverviewPage() {
  const isAdmin = useIsAdmin()
  const overview = useQuery({ queryKey: ['gateway', 'overview'], queryFn: gatewayApi.overview, refetchInterval: 5000 })
  const feed = useQuery({ queryKey: ['gateway', 'notifications'], queryFn: gatewayApi.activity.notifications, refetchInterval: 10_000 })
  const o = overview.data
  return (
    <GatewayShell crumbs={[{ label: 'Overview', heading: true }]}>
      <div className="pane" data-testid="gateway-overview">
        <div className="page-head">
          <h1 className="page-title">DbDataGateway</h1>
          <span className="page-note" data-testid="gateway-version">{o ? versionNote(o) : ''}</span>
        </div>
        <ErrorBanner error={overview.error} />
        {o && (
          <div className="row" style={{ gap: 12, flexWrap: 'wrap', marginBottom: 18 }}>
            <Figure label="Data sources" value={o.data_sources} testId="figure-data-sources" />
            <Figure label="Users" value={o.users + o.windows_accounts} testId="figure-users" />
            <Figure label="Signed in" value={o.sessions} testId="figure-sessions" />
            <Figure label="Running queries" value={o.running_queries} testId="figure-queries" />
            <Figure label="Failures, last hour" value={o.failures_last_hour} testId="figure-failures" warn={o.failures_last_hour > 0} />
            <Figure label="Locked-out clients" value={o.locked_out_clients} testId="figure-lockouts" warn={o.locked_out_clients > 0} />
          </div>
        )}
        {o && (
          <div className="card flush" style={{ marginBottom: 18 }} data-testid="gateway-listeners">
            <div className="card-head"><span className="card-title">Listeners</span></div>
            {listeners(o).map((l) => (
              <div key={l.key} className="grid-row" style={{ gridTemplateColumns: '1.2fr 3fr 3fr', gap: 14 }} data-testid={`listener-${l.key}`}>
                <span>{l.label}</span>
                <span className="mono">{l.listen.join(', ') || 'off'}</span>
                <span className="hint">{l.names === undefined ? '' : l.names.length ? l.names.join(', ') : 'no host names: every name gets the Gateway\'s certificate'}</span>
              </div>
            ))}
          </div>
        )}
        <div className="card flush" data-testid="gateway-feed">
          <div className="card-head"><span className="card-title">What it last told you</span></div>
          {feed.data?.length === 0 && <div className="empty" data-testid="gateway-feed-empty">Nothing to report.</div>}
          {[...(feed.data ?? [])].reverse().map((n) => (
            <div key={n.id} className="grid-row" style={{ gridTemplateColumns: '1.2fr 4fr 1.4fr', gap: 14 }} data-testid="gateway-feed-item">
              <span className="mono">{n.kind}</span><span>{n.message}</span><span className="hint">{new Date(n.created).toLocaleString()}</span>
            </div>
          ))}
        </div>
        {!isAdmin && <p className="hint" style={{ marginTop: 12 }}>The other screens are for administrators.</p>}
      </div>
    </GatewayShell>
  )
}
