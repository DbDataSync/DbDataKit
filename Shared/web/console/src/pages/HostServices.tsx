import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ErrorBanner, request, useIsAdmin } from '@dbdatakit/shell'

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
  /** for a running service whose image no release the host holds attests, `unreleased <service> build`; else null */
  build?: string | null
}

/** A service's image before an upgrade and after it. */
export type HostImageChange = { service: string; before: string | null; after: string | null }

/** A commit a release was built from, with its page on GitHub. */
export type HostCommit = { commit: string; commitUrl: string | null }

/** Where the host's upgrades stand, as `GET /api/host/services` gives them. */
export type HostUpgradeData = {
  /** the release the services run and the commit it was built from; null when no release the host holds names every image */
  release?: { version: string; commit: string | null; commitUrl: string | null; byListedCommit: boolean } | null
  /** whom the host trusts a release of: the workflow on its refs, and the further commits the machine lists (trusted_release_commits) */
  trust?: { signer: string | null; commits: HostCommit[] } | null
  /** whether the console may ask the host for an upgrade, a rollback or a finish; `why` says why not */
  allowed: boolean
  why: string | null
  /** the way back the host keeps of its last upgrade */
  wayBack: { release: string; taken: string; state: string | null; images: HostImageChange[]; commit?: string | null; commitUrl?: string | null } | null
  wayBackProblem: string | null
  /** the work the host runs now: release (an upgrade), rollback or finish */
  running: { action: string; version: string; since: string; commit?: string | null; commitUrl?: string | null } | null
  /** how the last work the console asked for ended since the host started; `problem` is null when it went through, and `note` is what the host
   * says of work that went through, such as why the state container kept its image */
  last: { action: string; version: string; finished: string; problem: string | null; note?: string | null; commit?: string | null; commitUrl?: string | null } | null
}

export type HostServicesData = { underHost: boolean; problem: string | null; services: HostServiceRow[]; upgrade?: HostUpgradeData | null; upgradeProblem?: string | null }

export type HostUpgradeAccepted = { action: string; version: string; changes: HostImageChange[] }

export const hostApi = {
  services: () => request<HostServicesData>('/api/host/services'),
  upgrade: (version: string) => request<HostUpgradeAccepted>('/api/host/upgrade', { method: 'POST', body: JSON.stringify({ version }) }),
  rollback: () => request<HostUpgradeAccepted>('/api/host/rollback', { method: 'POST' }),
  finish: () => request<HostUpgradeAccepted>('/api/host/finish', { method: 'POST' }),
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
 * What the host service runs: each service with its image's digest, its state and the result of the host's checks before its start (its host folder's among them), as the host
 * tells the console's container. It has no control: the upgrades are in `HostUpgradeView`.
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
                <td className={STATUS_CLASS[s.status] ?? ''} data-testid="host-service-status">
                  {s.status}
                  {s.build && <> <span className="badge" data-testid="host-service-build" title="No release this host holds attests the image: it was built or pulled on the machine.">{s.build}</span></>}
                </td>
                <td className={s.problem ? 'error' : ''} data-testid="host-service-checks">{checkWords(s)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </>
  )
}

/** The words for a piece of work the host runs or ran. */
export function workWords(action: string, version: string): string {
  if (action === 'rollback') return `the rollback of the upgrade to release ${version}`
  if (action === 'finish') return `the finish of the upgrade to release ${version}`
  return `the upgrade to release ${version}`
}

const when = (at: string) => at.replace('T', ' ').slice(0, 16) + ' UTC'

/** A commit, shortened, as a link to its page on GitHub; nothing when the host named none. */
export function CommitLink({ commit, url }: { commit?: string | null; url?: string | null }) {
  if (!commit) return null
  const short = commit.slice(0, 12)
  return <> (commit {url ? <a href={url} target="_blank" rel="noreferrer" className="mono" data-testid="host-commit">{short}</a> : <span className="mono">{short}</span>})</>
}

export type HostUpgradeActions = {
  upgrade: (version: string) => void
  rollback: () => void
  finish: () => void
  busy: boolean
}

/**
 * Where the host's upgrades stand, with the way back of the last one: the release, when it was taken and each image it changed. An administrator
 * asks the host for an upgrade to a release by its version, a rollback or a finish; the host fetches and checks the release itself. Without
 * `actions` (a person who is not an administrator) the section only shows.
 */
export function HostUpgradeView({ data, actions }: { data: HostServicesData | undefined; actions?: HostUpgradeActions }) {
  const [version, setVersion] = useState('')
  if (!data?.underHost) return null
  if (data.upgradeProblem) return <div className="banner" data-testid="host-upgrade-problem">The host service could not be asked where its upgrades stand: {data.upgradeProblem}</div>
  const u = data.upgrade
  if (!u) return null
  const free = u.allowed && !u.running && actions && !actions.busy
  return (
    <div data-testid="host-upgrade" style={{ marginTop: 16 }}>
      <h3>Upgrades</h3>
      {u.release !== undefined && (
        <p data-testid="host-release">
          {u.release
            ? <>The services run release {u.release.version}<CommitLink commit={u.release.commit} url={u.release.commitUrl} />{u.release.byListedCommit ? ', which this machine trusts because its settings list that commit' : ''}.</>
            : 'No release this host holds names every image the services run.'}
        </p>
      )}
      {u.trust && u.trust.commits.length > 0 && (
        <p className="banner" data-testid="host-trust">
          Besides {u.trust.signer ?? 'the suite\'s release workflow'}, this machine trusts releases built at {u.trust.commits.map((c, i) => (
            <span key={c.commit}>{i > 0 ? ', ' : ''}{c.commitUrl ? <a href={c.commitUrl} target="_blank" rel="noreferrer" className="mono">{c.commit.slice(0, 12)}</a> : <span className="mono">{c.commit.slice(0, 12)}</span>}</span>
          ))} from any branch (trusted_release_commits in its settings).
        </p>
      )}
      {u.running && <div className="hint" data-testid="host-upgrade-running">The host runs {workWords(u.running.action, u.running.version)}<CommitLink commit={u.running.commit} url={u.running.commitUrl} />, since {when(u.running.since)}. The console stops for a moment while its container is made again.</div>}
      {u.last && (
        <div className={u.last.problem ? 'error' : 'ok'} data-testid="host-upgrade-last" data-outcome={u.last.problem ? 'failed' : 'ok'}>
          {u.last.problem
            ? <>The host could not run {workWords(u.last.action, u.last.version)}<CommitLink commit={u.last.commit} url={u.last.commitUrl} />: {u.last.problem}</>
            : <>The host ran {workWords(u.last.action, u.last.version)}<CommitLink commit={u.last.commit} url={u.last.commitUrl} /> at {when(u.last.finished)}.</>}
        </div>
      )}
      {u.last && !u.last.problem && u.last.note && <div className="banner" data-testid="host-upgrade-note">{u.last.note}</div>}
      {u.wayBackProblem && <div className="banner" data-testid="host-upgrade-wayback-problem">{u.wayBackProblem}</div>}
      {u.wayBack ? (
        <div data-testid="host-upgrade-wayback">
          <p>
            The host keeps the way back of the upgrade to release {u.wayBack.release}<CommitLink commit={u.wayBack.commit} url={u.wayBack.commitUrl} />, taken at {when(u.wayBack.taken)}: the state database as it was
            {u.wayBack.state ? <> (<span className="mono">{u.wayBack.state}</span>)</> : null}, the services' host folders and the images they ran. A rollback puts them back, and
            what the services wrote since the upgrade is lost. Keeping the upgrade drops the way back.
          </p>
          {u.wayBack.images.length > 0 && (
            <table className="table" style={{ width: '100%' }} data-testid="host-upgrade-images">
              <thead><tr><th>Service</th><th>Before</th><th>After</th></tr></thead>
              <tbody>
                {u.wayBack.images.map((c) => (
                  <tr key={c.service} data-service={c.service}><td>{c.service}</td><td className="mono">{c.before ?? 'none'}</td><td className="mono">{c.after ?? 'none'}</td></tr>
                ))}
              </tbody>
            </table>
          )}
          {actions && (
            <div style={{ margin: '8px 0' }}>
              <button type="button" className="btn btn-sm" disabled={!free} data-testid="host-upgrade-rollback"
                onClick={() => { if (window.confirm(`Roll back the upgrade to release ${u.wayBack!.release}? The host stops every service, puts the state database and the host folders back as they were before it, and starts the images of before. What the services wrote since the upgrade is lost.`)) actions.rollback() }}>
                Roll back
              </button>{' '}
              <button type="button" className="btn btn-sm" disabled={!free} data-testid="host-upgrade-finish"
                onClick={() => { if (window.confirm(`Keep the upgrade to release ${u.wayBack!.release}? The host drops its way back, and the upgrade can no longer be rolled back.`)) actions.finish() }}>
                Keep the upgrade
              </button>
            </div>
          )}
        </div>
      ) : (
        <p className="hint" data-testid="host-upgrade-no-wayback">The host keeps no way back of an upgrade.</p>
      )}
      {!u.allowed && u.why && <p className="hint" data-testid="host-upgrade-why">The console cannot ask this host for an upgrade: {u.why}.</p>}
      {actions && u.allowed && (
        <form data-testid="host-upgrade-form" onSubmit={(e) => {
          e.preventDefault()
          const v = version.trim()
          if (v && window.confirm(`Upgrade to release ${v}? The host fetches the release and checks it, pulls its images, then stops every service, keeps a way back and starts the new images.`)) actions.upgrade(v)
        }}>
          <label>Release <input className="input mono" value={version} onChange={(e) => setVersion(e.target.value)} placeholder="2026.12.20.900" data-testid="host-upgrade-version" /></label>{' '}
          <button type="submit" className="btn btn-sm btn-primary" disabled={!free || !version.trim()} data-testid="host-upgrade-submit">Upgrade</button>
        </form>
      )}
    </div>
  )
}

/** The posture page's section on the host: what the host service runs and its upgrades, as `GET /api/host/services` reads them. */
export function HostServicesPanel() {
  const isAdmin = useIsAdmin()
  const client = useQueryClient()
  const host = useQuery({
    queryKey: ['host', 'services'],
    queryFn: hostApi.services,
    retry: false,
    // while the host runs work the console asked for, its outcome is asked for again
    refetchInterval: (q) => (q.state.data?.upgrade?.running ? 5000 : false),
  })
  const [accepted, setAccepted] = useState<string | null>(null)
  const ask = useMutation({
    mutationFn: (work: { action: 'release' | 'rollback' | 'finish'; version?: string }) =>
      work.action === 'release' ? hostApi.upgrade(work.version!) : work.action === 'rollback' ? hostApi.rollback() : hostApi.finish(),
    onSuccess: (a) => {
      setAccepted(`The host accepted ${workWords(a.action, a.version)}.`)
      void client.invalidateQueries({ queryKey: ['host', 'services'] })
    },
  })
  const actions: HostUpgradeActions | undefined = isAdmin
    ? { upgrade: (version) => ask.mutate({ action: 'release', version }), rollback: () => ask.mutate({ action: 'rollback' }), finish: () => ask.mutate({ action: 'finish' }), busy: ask.isPending }
    : undefined
  return (
    <section data-testid="host-services-panel" style={{ marginTop: 24 }}>
      <h2>What the host runs</h2>
      <p className="hint">
        Each service the host service on this machine runs, with its image's digest, its state and the checks the host makes before it starts it, such as its host folder's. The host's settings file is changed on its machine; an administrator can ask the host here for an upgrade to a release, and roll it back.
      </p>
      <ErrorBanner error={host.error} />
      <HostServicesView data={host.data} />
      <ErrorBanner error={ask.error} />
      {accepted && <div className="ok" data-testid="host-upgrade-accepted">{accepted}</div>}
      <HostUpgradeView data={host.data} actions={actions} />
    </section>
  )
}
