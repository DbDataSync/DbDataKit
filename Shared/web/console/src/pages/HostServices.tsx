import { useQuery } from '@tanstack/react-query'
import { ErrorBanner, request } from '@dbdatakit/shell'

/** One service the host runs, as `GET /api/host/services` lists it. */
export type HostServiceRow = {
  service: string
  image: string | null
  digest: string | null
  /** running, starting, unhealthy, stopped, refused (the host did not start it; `problem` says why) or not started */
  status: string
  containerState: string | null
  health: string | null
  problem: string | null
}

export type HostServicesData = { underHost: boolean; problem: string | null; services: HostServiceRow[] }

export const hostApi = {
  services: () => request<HostServicesData>('/api/host/services'),
}

const STATUS_CLASS: Record<string, string> = { running: 'ok', starting: 'hint', unhealthy: 'error', stopped: 'error', refused: 'error', 'not started': 'hint' }

/**
 * What a row says about the host's checks before the service's start (its image, its image's user, its host folder): the host starts a container
 * only once they pass, so a service with a container passed them, and a refused service shows the host's reason.
 */
export function checkWords(row: HostServiceRow): string {
  if (row.problem) return row.problem
  return row.containerState ? 'passed' : 'not checked yet'
}

/**
 * What the host service runs, read only: each service with its image's digest, its state and the result of the host's checks before its start (its host folder's among them), as the host
 * tells the console's container. The host's settings file is changed on its machine, never here.
 */
export function HostServicesView({ data }: { data: HostServicesData | undefined }) {
  if (!data) return null
  if (!data.underHost) return <div className="empty" data-testid="host-services-outside">This console does not run under the host service, so there is no host to show.</div>
  return (
    <>
      {data.problem && <div className="banner" data-testid="host-services-problem">The host service could not be asked what it runs: {data.problem}</div>}
      {data.services.length > 0 && (
        <table className="table" style={{ width: '100%' }} data-testid="host-services-table">
          <thead><tr><th>Service</th><th>Image digest</th><th>State</th><th>Checks before its start</th></tr></thead>
          <tbody>
            {data.services.map((s) => (
              <tr key={s.service} data-testid="host-service" data-service={s.service} data-status={s.status}>
                <td>{s.service}</td>
                <td className="mono" title={s.image ?? undefined} data-testid="host-service-digest">{s.digest ?? s.image ?? 'unknown'}</td>
                <td className={STATUS_CLASS[s.status] ?? ''} data-testid="host-service-status">{s.status}</td>
                <td className={s.problem ? 'error' : ''} data-testid="host-service-checks">{checkWords(s)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </>
  )
}

/** The posture page's section on the host: what the host service runs, as `GET /api/host/services` reads it. */
export function HostServicesPanel() {
  const host = useQuery({ queryKey: ['host', 'services'], queryFn: hostApi.services, retry: false })
  return (
    <section data-testid="host-services-panel" style={{ marginTop: 24 }}>
      <h2>What the host runs</h2>
      <p className="hint">
        Each service the host service on this machine runs, with its image's digest, its state and the checks the host makes before it starts it, such as its host folder's. Read only: the host's settings file is changed on its machine.
      </p>
      <ErrorBanner error={host.error} />
      <HostServicesView data={host.data} />
    </section>
  )
}
