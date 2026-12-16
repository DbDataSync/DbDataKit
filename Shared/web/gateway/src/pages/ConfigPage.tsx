import { useQuery } from '@tanstack/react-query'
import { Link as ConsoleLink, useParams } from 'react-router-dom'
import { ErrorBanner, Link, useIsAdmin, useModule } from '@dbdatakit/shell'
import { gatewayApi } from '../api'
import { GatewayShell } from '../GatewayShell'

const crumbs = [{ label: 'Configuration history', heading: true }]

/**
 * The changes this Gateway's configuration folder had while it was a git repository of its own, who made them and when. Secrets are masked in what a
 * change shows. The console's configuration history has every change since; inside the console the page links to it.
 */
export function ConfigHistoryPage() {
  const isAdmin = useIsAdmin()
  const { host } = useModule()
  const history = useQuery({ queryKey: ['gateway', 'history'], queryFn: gatewayApi.history.list, enabled: isAdmin })
  if (!isAdmin) return <GatewayShell crumbs={crumbs}><div className="pane"><div className="empty">This screen is for administrators.</div></div></GatewayShell>
  return (
    <GatewayShell crumbs={crumbs}>
      <div className="pane" data-testid="gateway-config-history">
        <div className="page-head"><h1 className="page-title">Configuration history</h1><span className="page-note">The console keeps this Gateway&apos;s configuration and records each change with the person who made it. Below are the changes from before, when the folder was a git repository of its own.</span><Link to="/settings" className="btn" data-testid="config-edit-settings">Edit server settings</Link></div>
        {host && <p className="hint"><ConsoleLink to={`/config-history?path=${encodeURIComponent(`servers/${host.serverId}/`)}`} data-testid="config-console-history">This Gateway&apos;s configuration history in the console</ConsoleLink></p>}
        <ErrorBanner error={history.error} />
        <div className="card flush" data-testid="commits-table">
          {(history.data ?? []).length === 0 && !history.isLoading && <div className="empty">This folder was never a git repository of its own, so every change is in the console&apos;s history.</div>}
          {(history.data ?? []).map((c) => (
            <div key={c.sha} className="grid-row" style={{ gridTemplateColumns: '1fr 4fr 2fr 2fr', gap: 14 }} data-testid={`commit-${c.sha}`}>
              <Link to={`/config/${c.sha}`} className="mono">{c.sha.slice(0, 8)}</Link><span>{c.message}</span><span>{c.author}</span><span>{new Date(c.when).toLocaleString()}</span>
            </div>
          ))}
        </div>
      </div>
    </GatewayShell>
  )
}

/** What one change did to each file. */
export function ConfigCommitPage() {
  const { sha = '' } = useParams()
  const isAdmin = useIsAdmin()
  const commit = useQuery({ queryKey: ['gateway', 'history', sha], queryFn: () => gatewayApi.history.commit(sha), enabled: isAdmin })
  const c = commit.data
  return (
    <GatewayShell crumbs={[{ label: 'Configuration history', to: '/config' }, { label: sha.slice(0, 8), heading: true }]}>
      <div className="pane" data-testid="gateway-config-commit">
        <ErrorBanner error={commit.error} />
        {c && <div className="page-head"><h1 className="page-title">{c.message}</h1></div>}
        {c?.truncated && <div className="hint">This change is large; only part of it is shown.</div>}
        {(c?.changes ?? []).map((f) => (
          <div className="card" key={f.path} style={{ marginBottom: 16 }} data-testid={`change-${f.path}`}>
            <div className="card-head"><span className="card-title mono">{f.path}</span><span className="hint">{f.kind}</span></div>
            <div className="card-body" style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 16 }}>
              <pre className="mono" data-testid="change-before">{f.before ?? ''}</pre><pre className="mono" data-testid="change-after">{f.after ?? ''}</pre>
            </div>
          </div>
        ))}
      </div>
    </GatewayShell>
  )
}
