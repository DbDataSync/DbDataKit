import { useQuery } from '@tanstack/react-query'
import { ErrorBanner, PRODUCT, PRODUCT_WORD } from '@dbdatakit/shell'
import { consoleApi } from '../api'
import { loadConnections, type ConnectionRow } from '../connections'
import { ConsoleShell } from '../ConsoleShell'
import { ConnectionInventory } from './ConnectionInventory'
import { OutsideConnections } from './OutsideConnections'
import { StateConnections } from './StateConnections'

const columns = '1.2fr 1.6fr 0.8fr 1fr 2.2fr'
const product: Record<ConnectionRow['product'], string> = { [PRODUCT.gateway]: PRODUCT_WORD[PRODUCT.gateway] }

/**
 * The data sources of every Gateway in one list, each read from its server through the relay, then the connections the console keeps itself. A connection reaches a Runner only when a slot is bound to it there (the Bindings page hands
 * the Runner its copy); there is no copy between servers here. Design: docs/channel-bindings.md#the-runner-what-it-keeps-and-how-the-console-hands-it-a-connection
 */
export function ConnectionsPage() {
  const instances = useQuery({ queryKey: ['instances'], queryFn: consoleApi.instances.list })
  const servers = instances.data ?? []
  const view = useQuery({
    queryKey: ['connections', servers.map((s) => `${s.id}:${s.reachable}`).join(',')],
    queryFn: () => loadConnections(servers),
    enabled: instances.isSuccess,
    refetchInterval: 30_000,
  })
  const rows = view.data?.rows ?? []

  return (
    <ConsoleShell crumbs={[{ label: 'Connections', heading: true }]}>
      <div className="pane" data-testid="connections-page">
        <div className="page-head">
          <h1 className="page-title">Connections</h1>
          <span className="page-note">The data sources of your Gateways, and the connections to outside systems and model providers this console keeps.</span>
        </div>
        <ErrorBanner error={instances.error ?? view.error} />
        {(view.data?.problems ?? []).map((p) => (
          <div key={p.server} className="empty" data-testid="connections-problem">{`${p.server} did not answer: ${p.message}`}</div>
        ))}
        {view.isSuccess && rows.length === 0 && <div className="empty" data-testid="connections-none">No connection on the servers that answered.</div>}
        {rows.length > 0 && (
          <div className="card flush" data-testid="connections-rows">
            <div className="grid-head" style={{ gridTemplateColumns: columns, gap: 14 }}><span>Server</span><span>Name</span><span>Kind</span><span>Engine</span><span>Detail</span></div>
            {rows.map((row) => (
              <div key={row.key} className="grid-row" style={{ gridTemplateColumns: columns, gap: 14 }} data-testid="connection-row" data-server={row.serverName} data-name={row.name}>
                <span>{row.serverName} <span className="page-note">({product[row.product]})</span></span>
                <span className="mono">{row.name}</span>
                <span data-testid="connection-kind">{row.kind}</span>
                <span className="mono">{row.engine}</span>
                <span data-testid="connection-detail">{row.detail}</span>
              </div>
            ))}
          </div>
        )}
        <OutsideConnections />
        <ConnectionInventory />
        <StateConnections />
      </div>
    </ConsoleShell>
  )
}
