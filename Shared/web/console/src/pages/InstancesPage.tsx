import { useEffect, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ErrorBanner, Field, isManagedProduct, PRODUCT, request, useIsAdmin } from '@dbdatakit/shell'
import { consoleApi, instancesKey, linksKey, type GroupInstance, type InstanceSummary } from '../api'
import { Link } from 'react-router-dom'
import { ConsoleShell } from '../ConsoleShell'
import { linkDone, linkPurpose, linkableServers, unlinkDone } from '../linkServers'
import { offersState } from '../stateApi'
import { availableKey, upgradeApi } from '../upgradeApi'
import { certificateLine, issuedCertificates, ownCertificateLine, type OwnCertificate } from '../certificates'

const COLUMNS = '1.4fr 1.4fr 1.8fr 2fr 1fr'

/** What the person should read about a server: how it answered, and if it did not, why. */
export function statusOf(instance: InstanceSummary): { text: string; tone: 'ok' | 'warn' | 'bad' } {
  // a server more than one compatibility generation from this console (plan 24a UC05): the message says how far apart they are and which side to upgrade
  if (instance.outsideSupport) return { text: `Outside N and N-1: ${instance.outsideSupport}`, tone: 'bad' }
  if (!instance.reachable) return { text: `Unreachable: ${instance.problem ?? 'no answer'}`, tone: 'bad' }
  if (instance.ready === false) return { text: 'Not ready', tone: 'warn' }
  return { text: 'Ready', tone: 'ok' }
}

/** The instances of a server's group as the console lists them; a server that reported none is one instance at its own address. */
export function groupInstances(instance: InstanceSummary): GroupInstance[] {
  return instance.instances?.length ? instance.instances : [{ url: instance.url, reachable: instance.reachable, problem: instance.problem, called: true }]
}

/** What the person reads about one instance of a group: whether it answers, and whether the console calls the group there now. */
export function instanceLine(member: GroupInstance): string {
  if (!member.reachable) return `does not answer: ${member.problem ?? 'no answer'}`
  return member.called ? 'answers; the console calls the group here' : 'answers'
}

/**
 * The servers this console manages: how each answers, its suite certificates, linking a Runner group with a Gateway group, handing an instance its
 * group's key, and forgetting one (which revokes its certificates).
 * Administrators only; the API enforces it, and this screen says so rather than showing a viewer a list that would 403.
 */
export function InstancesPage() {
  const isAdmin = useIsAdmin()
  const queryClient = useQueryClient()
  // Asked again every few seconds, so a server that stops answering shows as unreachable without anyone pressing anything.
  const instances = useQuery({ queryKey: instancesKey, queryFn: consoleApi.instances.list, enabled: isAdmin, refetchInterval: 10_000 })
  // the feed's newest release per server (plan 24a UC08), asked less often than the servers; a feed that cannot be read says nothing here (the Upgrades screen says why)
  const available = useQuery({ queryKey: availableKey, queryFn: () => upgradeApi.available(false), enabled: isAdmin, refetchInterval: 60_000, retry: false })
  // the feed is read per product the servers report: a server just joined (or one that has just started to answer) changes what is asked, so ask again then, not a minute later
  const servers = (instances.data ?? []).map((i) => `${i.id}:${i.product ?? ''}:${i.version ?? ''}`).join('|')
  useEffect(() => { if (isAdmin && servers) void queryClient.invalidateQueries({ queryKey: availableKey }) }, [servers, isAdmin, queryClient])
  const [linkFrom, setLinkFrom] = useState('')
  const [linkTo, setLinkTo] = useState('')
  const links = useQuery({ queryKey: linksKey, queryFn: consoleApi.instances.links, enabled: isAdmin, refetchInterval: 30_000 })
  const link = useMutation({
    mutationFn: () => consoleApi.instances.link(linkFrom, linkTo),
    onSuccess: () => { unlink.reset(); void queryClient.invalidateQueries({ queryKey: linksKey }) },
  })
  const unlink = useMutation({
    mutationFn: (pair: { from: string; to: string }) => consoleApi.instances.unlink(pair.from, pair.to),
    onSuccess: () => { link.reset(); void queryClient.invalidateQueries({ queryKey: linksKey }) },
  })
  // plan 28c E20d: another instance of a runner group (same state database) is given the group's key, so a login sent to any instance is read by all
  const [joinServer, setJoinServer] = useState('')
  const [joinUrl, setJoinUrl] = useState('')
  const join = useMutation({
    mutationFn: () => consoleApi.instances.join(joinServer, joinUrl.trim() || null),
    onSuccess: () => { setJoinUrl('') },
  })
  // the repair of a console copy of the group's key that is lost or does not open the group's state: the instance at the address (or the registered one) sends its key
  const take = useMutation({
    mutationFn: () => consoleApi.instances.takeGroupKey(joinServer, joinUrl.trim() || null),
    onSuccess: () => { setJoinUrl(''); join.reset() },
  })
  const forget = useMutation({
    mutationFn: (id: string) => consoleApi.instances.forget(id),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: instancesKey }),
  })
  const forgetInstance = useMutation({
    mutationFn: (target: { id: string; url: string }) => consoleApi.instances.forgetInstance(target.id, target.url),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: instancesKey }),
  })

  // the certificate of this console's listener for people, which it renews itself
  const own = useQuery({ queryKey: ['console', 'certificate'], queryFn: () => request<OwnCertificate>('/api/v1/certificate'), enabled: isAdmin, refetchInterval: 60_000, retry: false })
  const reachable = (instances.data ?? []).filter((i) => i.reachable)
  const linkers = linkableServers(reachable)
  const gateways = reachable.filter((i) => i.product === PRODUCT.gateway)
  const runnerGroups = reachable.filter((i) => i.product === PRODUCT.runner)

  if (!isAdmin) {
    return (
      <ConsoleShell crumbs={[{ label: 'Servers', heading: true }]}>
        <div className="pane"><div className="empty">This screen is for administrators.</div></div>
      </ConsoleShell>
    )
  }

  return (
    <ConsoleShell crumbs={[{ label: 'Servers', heading: true }]}>
      <div className="pane" data-testid="instances-page">
        <div className="page-head">
          <h1 className="page-title">Servers</h1>
          <span className="page-note">The DbData servers this console manages. <Link to="/add-server" data-testid="instances-add-server-link">Add a server</Link> makes the command a server joins with; the join gives the server a suite certificate, which the server renews itself. <Link to="/trust-policy" data-testid="instances-trust-policy-link">Trust policy</Link>: which servers may call which.</span>
        </div>

        <ErrorBanner error={instances.error ?? forget.error ?? forgetInstance.error} />

        <div className="page-note" style={{ marginBottom: 10 }}>
          <Link to="/state/console" data-testid="console-state-link">This console&apos;s own state</Link> (read-only here: its move is the command line). <Link to="/upgrades" data-testid="upgrades-link">Upgrades</Link>: what is available and upgrading a server.
        </div>

        {own.data && (() => {
          return (
            <div className="page-note" style={{ marginBottom: 10 }} data-testid="console-certificate">
              {ownCertificateLine(own.data)}
            </div>
          )
        })()}

        <div className="card flush" data-testid="instances-table">
          <div className="grid-head" style={{ gridTemplateColumns: COLUMNS, gap: 14 }}>
            <span>Name</span><span>Product</span><span>Status</span><span>Address</span><span></span>
          </div>
          {instances.isLoading && <div className="empty">Loading…</div>}
          {!instances.isLoading && (instances.data ?? []).length === 0 && <div className="empty" data-testid="instances-empty">No server has joined yet.</div>}
          {(instances.data ?? []).map((instance) => {
            const status = statusOf(instance)
            return (
              <div key={instance.id} className="grid-row" style={{ gridTemplateColumns: COLUMNS, gap: 14 }} data-testid={`instance-row-${instance.name}`}>
                <span>{instance.name}</span>
                <span className="mono">{instance.product ?? '—'} {instance.version ?? ''}{instance.generation ? <span className="hint" data-testid="instance-generation"> generation {instance.generation}</span> : null}</span>
                <span>
                  <span data-testid="instance-status" data-tone={status.tone}>{status.text}</span>
                  {(() => {
                    const row = available.data?.servers.find((s) => s.id === instance.id)
                    return row?.newerAvailable
                      ? <div className="hint" data-testid="instance-newer" data-outside={row.outsideAfterRelease ? 'true' : 'false'}>Newer available: {row.newest}{row.outsideAfterRelease ? ' (outside N-1 after this release)' : ''}</div>
                      : null
                  })()}
                  {certificateLine(instance.certificate) && (
                    <details className="hint" data-testid="instance-certificate">
                      <summary>{certificateLine(instance.certificate)}</summary>
                      <ul className="mono" data-testid="instance-certificate-listed">{issuedCertificates(instance.certificate).map((line) => <li key={line}>{line}</li>)}</ul>
                    </details>
                  )}
                  {instance.certificate?.warning && <div data-testid="instance-certificate-warning" data-tone="warn">{instance.certificate.warning}</div>}
                </span>
                <span className="mono">
                  {groupInstances(instance).length > 1
                    ? (
                      <ul style={{ margin: 0, paddingLeft: 16 }} data-testid="instance-group-instances">
                        {groupInstances(instance).map((member, index) => (
                          <li key={member.url} data-testid="instance-group-instance" data-reachable={member.reachable ? 'true' : 'false'} data-called={member.called ? 'true' : 'false'}>
                            {member.url}{' '}
                            <span className="hint" data-tone={member.reachable ? 'ok' : 'bad'}>{instanceLine(member)}</span>
                            {index > 0 && (
                              <button type="button" className="btn btn-sm" disabled={forgetInstance.isPending}
                                title="This instance no longer runs at this address: the group and its other instances stay."
                                onClick={() => forgetInstance.mutate({ id: instance.id, url: member.url })} data-testid="instance-group-forget-button">Forget instance</button>
                            )}
                          </li>
                        ))}
                      </ul>
                    )
                    : instance.url}
                </span>
                <span className="row" style={{ gap: 8 }}>
                  {instance.reachable && isManagedProduct(instance.product) && (
                    <Link to={`/servers/${instance.id}`} className="btn btn-primary" data-testid="instance-open-link">Open</Link>
                  )}
                  {instance.reachable && offersState(instance.product) && (
                    <Link to={`/state/${instance.id}`} className="btn" data-testid="instance-state-link">State</Link>
                  )}
                  <button type="button" className="btn" disabled={forget.isPending} onClick={() => forget.mutate(instance.id)} data-testid="instance-forget-button">Forget</button>
                </span>
              </div>
            )
          })}
        </div>

        {runnerGroups.length > 0 && (
          <div className="card" style={{ marginTop: 20 }} data-testid="join-card">
            <div className="card-head"><span className="card-title">Join an instance to a runner group</span></div>
            <div className="card-body">
              <span className="hint">Instances of a runner on one state database are one group. The console hands an instance the group&apos;s key at its address, which must present a suite certificate of the group, so a login sent to any instance is read by all. Leave the address empty to give the registered instance the key again.</span>
              <ErrorBanner error={join.error} />
              <Field label="Runner group">
                <select className="input" value={joinServer} onChange={(e) => { setJoinServer(e.target.value); join.reset() }} data-testid="join-server-select">
                  <option value="">Choose…</option>
                  {runnerGroups.map((i) => <option key={i.id} value={i.id}>{i.name}</option>)}
                </select>
              </Field>
              <Field label="Instance address">
                <input className="input" placeholder="https://runner-2.example:7840" value={joinUrl} onChange={(e) => setJoinUrl(e.target.value)} data-testid="join-url-input" />
              </Field>
              <button type="button" className="btn btn-primary" disabled={join.isPending || !joinServer} onClick={() => join.mutate()} data-testid="join-button">
                {join.isPending ? 'Joining…' : 'Join'}
              </button>{' '}
              <button type="button" className="btn" disabled={take.isPending || !joinServer} onClick={() => take.mutate()} data-testid="take-key-button"
                title="When a join says the console's copy of the group's key does not open the group's state: the instance at the address (or the registered one) sends the key it holds, and the console keeps it in place of its copy.">
                {take.isPending ? 'Taking…' : "Take the group's key"}
              </button>
              {join.isSuccess && <div className="hint" data-testid="join-done">{join.data.instance} {join.data.already ? 'already held' : 'now holds'} the key of {join.data.server}.</div>}
              <ErrorBanner error={take.error} />
              {take.isSuccess && <div className="hint" data-testid="take-key-done">{take.data.changed ? `The console's copy of the key of ${take.data.server} is now the key ${take.data.instance} holds. Join the instances that were refused again.` : `The console's copy of the key of ${take.data.server} is already the key ${take.data.instance} holds.`}</div>}
            </div>
          </div>
        )}

        {linkers.length > 0 && gateways.length > 0 && (
          <div className="card" style={{ marginTop: 20 }} data-testid="link-card">
            <div className="card-head"><span className="card-title">Link a Runner group to a gateway group</span></div>
            <div className="card-body">
              <span className="hint" data-testid="link-purpose">{linkPurpose()}</span>
              <ErrorBanner error={link.error} />
              <Field label="Server">
                <select className="input" value={linkFrom} onChange={(e) => { setLinkFrom(e.target.value); link.reset() }} data-testid="link-from-select">
                  <option value="">Choose…</option>
                  {linkers.map((i) => <option key={i.id} value={i.id}>{i.name}</option>)}
                </select>
              </Field>
              <Field label="Gateway">
                <select className="input" value={linkTo} onChange={(e) => { setLinkTo(e.target.value); link.reset() }} data-testid="link-to-select">
                  <option value="">Choose…</option>
                  {gateways.map((i) => <option key={i.id} value={i.id}>{i.name}</option>)}
                </select>
              </Field>
              <button type="button" className="btn btn-primary" disabled={link.isPending || !linkFrom || !linkTo} onClick={() => link.mutate()} data-testid="link-button">
                {link.isPending ? 'Linking…' : 'Link'}
              </button>
              {link.isSuccess && <div className="hint" data-testid="link-done">{linkDone(link.data.from, link.data.to, link.data.rules, link.data.replaced)}</div>}
            </div>
          </div>
        )}

        {(links.data?.links.length ?? 0) + (links.data?.unlinked.length ?? 0) > 0 && (
          <div className="card" style={{ marginTop: 20 }} data-testid="links-card">
            <div className="card-head"><span className="card-title">Links of Runner groups and gateway groups</span></div>
            <div className="card-body">
              <ErrorBanner error={unlink.error} />
              {unlink.isSuccess && <div className="hint" data-testid="unlink-done">{unlinkDone(unlink.data.from, unlink.data.to, unlink.data.rules)}</div>}
              <table className="table">
                <thead><tr><th>Runner group</th><th>Gateway group</th><th>State</th><th /></tr></thead>
                <tbody>
                  {(links.data?.links ?? []).map((l) => (
                    <tr key={`${l.runnerGroup}/${l.gatewayGroup}`} data-testid="link-row">
                      <td>{l.runner ?? l.runnerGroup}</td>
                      <td>{l.gateway ?? l.gatewayGroup}</td>
                      <td>{l.problem ?? 'Linked'}</td>
                      <td>
                        {l.runnerId && l.gatewayId && (
                          <button type="button" className="btn" disabled={unlink.isPending} onClick={() => unlink.mutate({ from: l.runnerId!, to: l.gatewayId! })} data-testid="unlink-button">Unlink</button>
                        )}
                      </td>
                    </tr>
                  ))}
                  {(links.data?.unlinked ?? []).map((u) => (
                    <tr key={`${u.kind}/${u.group}`} data-testid="unlinked-row">
                      <td colSpan={4}>{u.warning}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>
        )}
      </div>
    </ConsoleShell>
  )
}
