import { useQuery } from '@tanstack/react-query'
import { ErrorBanner, useIsAdmin } from '@dbdatakit/shell'
import { gatewayApi } from '../api'
import { GatewayShell } from '../GatewayShell'

/** The certificate the gateway presents and how it is renewed: by the console it joined, or by the gateway itself when it joined none. */
export function TlsPage() {
  const isAdmin = useIsAdmin()
  const certificate = useQuery({ queryKey: ['gateway', 'certificate'], queryFn: gatewayApi.certificate.get, enabled: isAdmin })
  if (!isAdmin) return <GatewayShell crumbs={[{ label: 'Certificate', heading: true }]}><div className="pane"><div className="empty">This screen is for administrators.</div></div></GatewayShell>
  const c = certificate.data
  return (
    <GatewayShell crumbs={[{ label: 'Certificate', heading: true }]}>
      <div className="pane" data-testid="gateway-tls">
        <div className="page-head"><h1 className="page-title">Certificate</h1><span className="page-note">What the gateway presents to clients and to the console.</span></div>
        <ErrorBanner error={certificate.error} />
        {c && !c.present && <div className="empty" data-testid="tls-none">TLS is off, so there is no certificate.</div>}
        {c?.present && (
          <div className="card" data-testid="tls-details">
            <div className="card-body">
              <table className="kv" data-testid="tls-table"><tbody>
                {([
                  ['Source', c.mode], ['Subject', c.subject ?? ''], ['Self-signed', c.self_signed ? 'yes' : 'no'], ['Thumbprint', c.thumbprint ?? ''],
                  ['Valid until', c.not_after ? new Date(c.not_after).toLocaleString() : ''], ['Days left', String(c.days_left ?? '')], ['Renewal due', c.needs_renewal ? 'yes' : 'no'], ['Names', (c.names ?? []).join(', ')],
                  ['Fingerprint', c.fingerprint ?? ''], ['Next certificate', c.staged ? `${c.staged.fingerprint} (made, not served yet)` : 'none'],
                ] as const).map(([k, v]) => <tr key={k}><th style={{ textAlign: 'left', paddingRight: 24 }}>{k}</th><td className="mono">{v}</td></tr>)}
              </tbody></table>
            </div>
          </div>
        )}
        {c?.present && (
          <p className="page-note" style={{ marginTop: 16 }} data-testid="tls-renewal">
            {c.renewable
              ? `The console this gateway joined renews this certificate in the ${c.renew_before_days} days before it ends, and trusts the new one before the gateway serves it. A gateway that joined no console renews it itself.`
              : 'This certificate comes from a file or the certificate store: replace it there, and the gateway serves the new one within minutes.'}
          </p>
        )}
      </div>
    </GatewayShell>
  )
}
