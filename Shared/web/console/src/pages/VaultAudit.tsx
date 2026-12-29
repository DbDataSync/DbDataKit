import { useEffect, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ErrorBanner, Field, useIsAdmin } from '@dbdatakit/shell'
import { consoleApi, type VaultAuditSearched, type VaultAuditSettings } from '../api'

const columns = '1.6fr 2.4fr 0.8fr 3fr 0.8fr'
const key = ['vault-audit']

/** The form's settings as they are saved: an empty field is no syslog server and no certificate. */
export function chosenSettings(days: string, syslog: string, syslogCa: string): VaultAuditSettings {
  return { days: Number(days), syslog: syslog.trim() || null, syslogCa: syslogCa.trim() || null }
}

/** A `datetime-local` value (the reader's own time) as the time the search takes; empty stays empty. */
export function searchTime(local: string): string {
  const at = local ? new Date(local) : null
  return at && !Number.isNaN(at.getTime()) ? at.toISOString() : ''
}

/** What a search found: the entries newest first, which node was searched, and the nodes it could not search. */
export function VaultAuditFoundView({ found }: { found: VaultAuditSearched }) {
  return (
    <>
      {found.problem && <div className="empty" data-testid="vault-audit-problem">{found.problem}</div>}
      {found.node && <div className="page-note" data-testid="vault-audit-searched">{`Searched the node of the zone '${found.zone}' on ${found.node}.`}</div>}
      {found.notSearched.length > 0 && <div className="page-note" data-testid="vault-audit-not-searched">{`Not searched: the node${found.notSearched.length > 1 ? 's' : ''} on ${found.notSearched.join(', ')}. Each keeps its log on its own machine; a syslog server receives a copy of every node's.`}</div>}
      {!found.problem && found.entries.length === 0 && <div className="empty" data-testid="vault-audit-none">No request matches.</div>}
      {found.truncated && <div className="page-note" data-testid="vault-audit-truncated">There are more; narrow the time or name a certificate.</div>}
      {found.entries.length > 0 && (
        <div className="card flush" data-testid="vault-audit-rows">
          <div className="grid-head" style={{ gridTemplateColumns: columns, gap: 14 }}><span>Time</span><span>Certificate</span><span>Call</span><span>Path</span><span>Result</span></div>
          {found.entries.map((e, i) => (
            <div key={i} className="grid-row" style={{ gridTemplateColumns: columns, gap: 14 }} data-testid="vault-audit-row">
              <span>{new Date(e.time).toLocaleString()}</span>
              <span className="mono" title={`${e.commonName}, serial ${e.serial}, from ${e.remoteAddress}`}>{e.name || '(no certificate)'}</span>
              <span>{e.operation}</span>
              <span className="mono">{e.path}</span>
              <span title={e.error ?? undefined}>{e.allowed ? 'Allowed' : 'Refused'}</span>
            </div>
          ))}
        </div>
      )}
    </>
  )
}

/**
 * The audit log of the zones' OpenBao nodes, for an administrator: a search by certificate name and time of the node on the console's machine, and
 * the settings every node's host applies (the days kept, and the syslog server its host sends a copy to).
 */
export function VaultAudit() {
  const isAdmin = useIsAdmin()
  const client = useQueryClient()
  const settings = useQuery({ queryKey: key, queryFn: consoleApi.vaultAudit.get, enabled: isAdmin })
  const [days, setDays] = useState('30')
  const [syslog, setSyslog] = useState('')
  const [syslogCa, setSyslogCa] = useState('')
  const [certificate, setCertificate] = useState('')
  const [from, setFrom] = useState('')
  const [to, setTo] = useState('')
  useEffect(() => {
    if (!settings.data) return
    setDays(String(settings.data.days))
    setSyslog(settings.data.syslog ?? '')
    setSyslogCa(settings.data.syslogCa ?? '')
  }, [settings.data])
  const save = useMutation({
    mutationFn: () => consoleApi.vaultAudit.set(chosenSettings(days, syslog, syslogCa)),
    onSuccess: (saved) => client.setQueryData(key, saved),
  })
  const search = useMutation({ mutationFn: () => consoleApi.vaultAudit.search({ certificate: certificate.trim(), from: searchTime(from), to: searchTime(to), limit: 200 }) })

  if (!isAdmin) return null
  return (
    <section data-testid="vault-audit">
      <h2 className="card-title">Vault audit log</h2>
      <div className="page-note">Every request to an OpenBao node: which certificate read or changed which path, and when. Values are never readable in it. Without a time, the last 24 hours are searched.</div>
      <form className="row" style={{ gap: 12, flexWrap: 'wrap', alignItems: 'flex-end', margin: '8px 0' }} onSubmit={(e) => { e.preventDefault(); search.mutate() }}>
        <Field label="Certificate"><input className="input" value={certificate} placeholder="runner rn1" onChange={(e) => setCertificate(e.target.value)} data-testid="vault-audit-certificate" /></Field>
        <Field label="From"><input className="input" type="datetime-local" value={from} onChange={(e) => setFrom(e.target.value)} data-testid="vault-audit-from" /></Field>
        <Field label="To"><input className="input" type="datetime-local" value={to} onChange={(e) => setTo(e.target.value)} data-testid="vault-audit-to" /></Field>
        <button type="submit" className="btn" disabled={search.isPending} data-testid="vault-audit-search">Search</button>
      </form>
      <ErrorBanner error={search.error} />
      {search.data && <VaultAuditFoundView found={search.data} />}
      <form className="card" onSubmit={(e) => { e.preventDefault(); save.mutate() }} data-testid="vault-audit-settings">
        <h3 className="card-title">Settings</h3>
        <div className="row" style={{ gap: 12, flexWrap: 'wrap', alignItems: 'flex-start' }}>
          <Field label="Days kept"><input className="input" type="number" min={7} max={3650} value={days} onChange={(e) => setDays(e.target.value)} data-testid="vault-audit-days" /></Field>
          <Field label="Syslog server for a copy">
            <input className="input" style={{ minWidth: 320 }} value={syslog} placeholder="tls://logs.example.com:6514" onChange={(e) => setSyslog(e.target.value)} data-testid="vault-audit-syslog" />
            <div className="hint">tcp:// or tls://; empty for no copy. Each node's host sends from its own network.</div>
          </Field>
          {syslog.trim().startsWith('tls://') && (
            <Field label="Certificate the server's chains to (PEM)">
              <textarea className="input mono" rows={3} style={{ minWidth: 360 }} value={syslogCa} onChange={(e) => setSyslogCa(e.target.value)} data-testid="vault-audit-syslog-ca" />
              <div className="hint">Empty for a certificate the machine's own authorities signed.</div>
            </Field>
          )}
        </div>
        <ErrorBanner error={settings.error ?? save.error} />
        <button type="submit" className="btn" disabled={save.isPending || !settings.data} data-testid="vault-audit-save">Save</button>
        {save.isSuccess && <span className="hint" data-testid="vault-audit-saved">Saved. Each node's host applies it within a minute.</span>}
      </form>
    </section>
  )
}
