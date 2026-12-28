import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ApiError, ErrorBanner, Link, useIsAdmin, useNavigate } from '@dbdatakit/shell'
import { gatewayApi } from '../api'
import { GatewayShell } from '../GatewayShell'
import { passwordLine } from '../secrets'
import { DataSourceSlotsBox, mergeSecretSlots, refusedSlots } from './SlotBindingsBox'
import type { AdoptAnswer, DataSourceSecretSlot, DataSourceGrants, DataSourcePolicy, Diagnostic } from '../types'

const COLUMNS = '1.6fr 0.9fr 0.8fr 0.6fr 1.2fr 2.2fr'

/** The sentence under a published data source's grants (owner decision of 2026-11-08): they are the definition's, so this screen only shows them. */
export const GRANTED_BY_DEFINITION = 'Granted by the published definition; change them in the project and publish again'
export const GRANTED_BY_FILE = 'Granted by this data source’s file (`grants`, or `extensions.gateway.groups` in a file made by hand); change them in the text above'

/** Who may use a data source, read-only: the groups, or everyone, and where they come from. Nothing here changes them. */
export function GrantsView({ grants }: { grants: DataSourceGrants | null | undefined }) {
  if (!grants) return null
  return (
    <div className="card" style={{ marginTop: 16 }} data-testid="data-source-grants">
      <div className="card-head"><span className="card-title">Who may use it</span></div>
      <div className="card-body">
        {grants.everyone && <div data-testid="data-source-grants-everyone">Everyone who signs in to this Gateway.</div>}
        {!grants.everyone && grants.groups.length === 0 && <div className="hint" data-testid="data-source-grants-none">No group is granted: no user of the identity home may use this data source.</div>}
        {!grants.everyone && grants.groups.map((g) => <div key={g} className="mono" data-testid={`data-source-grants-group-${g}`}>{g}</div>)}
        <div className="hint" style={{ marginTop: 6 }} data-testid="data-source-grants-source">{grants.source === 'definition' ? GRANTED_BY_DEFINITION : GRANTED_BY_FILE}</div>
      </div>
    </div>
  )
}

export const POLICY_BY_DEFINITION = 'Set by the published definition; change it in the project and publish again. A publish replaces these fields whole.'
export const POLICY_BY_FILE = 'Set by this data source’s file (`extensions.gateway`); change it in the text above.'
export const BLOCKED_NOTE = 'A published definition never carries these: a data source a client publishes is read-only and reads no directories outside its database. Editing a published data source here is not supported; the next publish replaces the whole file.'

/** The serving policy, read-only: the fields and where they come from, and the two that only the file on disk sets. Nothing here changes them. */
export function PolicyView({ policy }: { policy: DataSourcePolicy | null | undefined }) {
  if (!policy) return null
  const fields = Object.entries(policy.fields)
  const blocked = Object.entries(policy.blocked)
  return (
    <div className="card" style={{ marginTop: 16 }} data-testid="data-source-policy">
      <div className="card-head"><span className="card-title">How it is served</span></div>
      <div className="card-body">
        {fields.length === 0 && <div className="hint" data-testid="data-source-policy-none">No serving policy is set: the Gateway’s defaults apply.</div>}
        {fields.map(([key, value]) => <div key={key} className="row" style={{ gap: 10 }} data-testid={`data-source-policy-${key}`}><span className="mono">{key}</span><span className="mono">{value}</span></div>)}
        <div className="hint" style={{ marginTop: 6 }} data-testid="data-source-policy-origin" data-origin={policy.origin}>{policy.origin === 'definition' ? POLICY_BY_DEFINITION : POLICY_BY_FILE}</div>
        <div style={{ marginTop: 10 }} data-testid="data-source-policy-blocked">
          {blocked.length === 0 && <div className="hint" data-testid="data-source-policy-blocked-none">allow_writes and allowed_directories are not set in the file: the data source reads only, and may read no files outside its database.</div>}
          {blocked.map(([key, value]) => <div key={key} className="row" style={{ gap: 10 }} data-testid={`data-source-policy-blocked-${key}`}><span className="mono">{key}</span><span className="mono">{value}</span><span className="hint">in the file</span></div>)}
          <div className="hint" style={{ marginTop: 6 }} data-testid="data-source-policy-blocked-note">{BLOCKED_NOTE}</div>
        </div>
      </div>
    </div>
  )
}

const keys = { list: ['gateway', 'data-sources'] as const, one: (name: string) => ['gateway', 'data-sources', name] as const }

/** The skeleton of a new data source: the shared connection format with the gateway's own settings under `extensions.gateway`. */
const TEMPLATE = (name: string) => `schema: connection/1
name: ${name}
engine: sqlserver
connection_string: "Server=HOST;Database=DB"
auth: { mode: sql, user: USER, password_secret: "env:${name.toUpperCase().replace(/[^A-Z0-9]/g, '_')}_PASSWORD" }
extensions:
  gateway:
    classifier: strict
`

export interface HandOverViewProps {
  /** The client ids that own definitions on this Gateway, offered as choices; any other id can be typed. */
  owners: string[]
  /** The data source's name, which keeps the list of choices of each row apart. */
  name: string
  /** The id of the client that manages the data source, if one does. */
  managedBy: string | null | undefined
  chosen: string
  busy: boolean
  done: AdoptAnswer | null
  failure: unknown
  onChoose: (client: string) => void
  onAdopt: () => void
}

/** The client a data source belongs to: its client id, or "by hand" when no client manages it. */
export function ownerLabel(managedBy: string | null | undefined): string {
  return managedBy ? managedBy : 'by hand'
}

/** One data source's hand-over, without its calls (so a test can draw it and press the button): type or choose a client id and hand the source over. */
export function HandOverView(p: HandOverViewProps) {
  const listId = `hand-over-owners-${p.name}`
  return (
    <span className="row" style={{ gap: 6, flexWrap: 'wrap' }} data-testid="hand-over">
      <input className="input sm" style={{ width: 170, flex: 'none' }} value={p.chosen} onChange={(e) => p.onChoose(e.target.value.trim())} list={listId} placeholder="Client id" data-testid="hand-over-client" aria-label="Client id" />
      <datalist id={listId}>{p.owners.map((o) => <option key={o} value={o} />)}</datalist>
      <button type="button" className="btn sm" disabled={p.chosen === '' || p.chosen === p.managedBy || p.busy} onClick={p.onAdopt} data-testid="hand-over-button">{p.busy ? 'Handing over…' : 'Hand over'}</button>
      {p.done && <span className="hint" data-testid="hand-over-done">{p.done.adopted ? `Handed to ${ownerLabel(p.done.managed_by)}.` : 'Already theirs.'}</span>}
      {p.failure != null && <span className="hint" role="alert" data-testid="hand-over-failed">{p.failure instanceof ApiError ? p.failure.message : 'The gateway did not answer. Try again.'}</span>}
    </span>
  )
}

function HandOver({ name, managedBy, owners }: { name: string; managedBy: string | null | undefined; owners: string[] }) {
  const queryClient = useQueryClient()
  const [chosen, setChosen] = useState('')
  const adopt = useMutation({
    mutationFn: () => gatewayApi.dataSources.adopt(name, chosen),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: keys.list }),
  })
  return <HandOverView owners={owners} name={name} managedBy={managedBy} chosen={chosen} busy={adopt.isPending} done={adopt.data ?? null} failure={adopt.error} onChoose={(c) => { setChosen(c); adopt.reset() }} onAdopt={() => adopt.mutate()} />
}

export function DataSourcesPage() {
  const isAdmin = useIsAdmin()
  const navigate = useNavigate()
  const sources = useQuery({ queryKey: keys.list, queryFn: gatewayApi.dataSources.list, enabled: isAdmin, refetchOnMount: 'always', refetchInterval: 10_000 })   // a publish by a client changes the list and the grants
  const owners = useQuery({ queryKey: ['gateway', 'owners'], queryFn: gatewayApi.owners, enabled: isAdmin, refetchOnMount: 'always' })
  const [name, setName] = useState('')
  if (!isAdmin) return <GatewayShell crumbs={[{ label: 'Data sources', heading: true }]}><div className="pane"><div className="empty">This screen is for administrators.</div></div></GatewayShell>
  return (
    <GatewayShell crumbs={[{ label: 'Data sources', heading: true }]}>
      <div className="pane" data-testid="gateway-data-sources">
        <div className="page-head">
          <h1 className="page-title">Data sources</h1>
          <span className="page-note">The databases clients can query. Each is a file; a change applies at once.</span>
        </div>
        <ErrorBanner error={sources.error ?? owners.error} />
        <div className="card flush" data-testid="data-sources-table">
          <div className="grid-head" style={{ gridTemplateColumns: COLUMNS, gap: 14 }}><span>Name</span><span>Engine</span><span>Access</span><span>Valid</span><span>Managed by</span><span>Hand to a client</span></div>
          {sources.isLoading && <div className="empty">Loading…</div>}
          {sources.data?.length === 0 && <div className="empty" data-testid="data-sources-empty">No data source yet.</div>}
          {(sources.data ?? []).map((s) => (
            <div key={s.name} className="grid-row auto" style={{ gridTemplateColumns: COLUMNS, gap: 14 }} data-testid={`data-source-${s.name}`}>
              <Link to={`/data-sources/${encodeURIComponent(s.name)}`} className="mono" data-testid="data-source-link">{s.name}</Link>
              <span>{s.engine ?? '—'}</span><span>{s.access ?? '—'}</span><span>{s.valid ? 'yes' : 'no'}</span>
              <span data-testid="data-source-owner">{ownerLabel(s.managed_by)}</span>
              <HandOver name={s.name} managedBy={s.managed_by} owners={owners.data ?? []} />
            </div>
          ))}
        </div>
        <div className="card" style={{ marginTop: 20 }}>
          <div className="card-head"><span className="card-title">New data source</span></div>
          <div className="card-body">
            <div className="row" style={{ gap: 10 }}>
              <input className="input" placeholder="name" value={name} onChange={(e) => setName(e.target.value)} data-testid="new-data-source-name" />
              <button type="button" className="btn btn-primary" disabled={!/^[A-Za-z][A-Za-z0-9_.-]{0,63}$/.test(name)} onClick={() => navigate(`/data-sources/${encodeURIComponent(name)}?new=1`)} data-testid="new-data-source-button">Start</button>
            </div>
          </div>
        </div>
      </div>
    </GatewayShell>
  )
}

function Diagnostics({ items }: { items: Diagnostic[] }) {
  if (items.length === 0) return null
  return (
    <div className="card flush" style={{ marginBottom: 12 }} data-testid="data-source-diagnostics">
      {items.map((d, i) => (
        <div key={i} className="grid-row" style={{ gridTemplateColumns: '0.8fr 0.7fr 4fr 1.4fr', gap: 14 }} data-testid="data-source-diagnostic">
          <span className="mono">{d.code}</span><span data-severity={d.severity}>{d.severity}</span>
          <span>{d.message}{d.fix ? ` ${d.fix}` : ''}</span><span className="mono">{d.file.split(/[\\/]/).pop()}{d.line > 0 ? `:${d.line}` : ''}</span>
        </div>
      ))}
    </div>
  )
}

/** The secrets this gateway keeps, with the line to write in the file for each (plan 33, UE16): the editor shows the reference, the Secrets screen sets the value. */
function SecretReferences() {
  const secrets = useQuery({ queryKey: ['gateway', 'secrets'], queryFn: gatewayApi.secrets.list, retry: false })
  return (
    <div className="card" style={{ marginTop: 16 }} data-testid="data-source-secrets">
      <div className="card-head"><span className="card-title">Secrets</span><Link to="/secrets" data-testid="data-source-secrets-link">Set or change a secret</Link></div>
      <div className="card-body">
        {secrets.isPending && <span className="hint" data-testid="data-source-secrets-loading">Reading the secrets…</span>}
        {secrets.isError && <span className="hint" role="alert" data-testid="data-source-secrets-error">The secrets could not be listed: {secrets.error instanceof Error ? secrets.error.message : String(secrets.error)}</span>}
        {secrets.data?.length === 0 && <span className="hint" data-testid="data-source-secrets-empty">No secret is kept yet. Set one on the Secrets screen, then write its reference in this file instead of the password.</span>}
        {(secrets.data ?? []).map((s) => (
          <div key={s.name} className="row" style={{ gap: 10, marginBottom: 4 }} data-testid={`data-source-secret-${s.name}`}>
            <span className="mono">{s.name}</span><code>{s.reference ? passwordLine(s.reference) : 'no reference listed'}</code>
          </div>
        ))}
      </div>
    </div>
  )
}

/** A write refused because the data source's address is not on the Gateway's outbound list: the address and the entry that would admit it (given to an administrator only). */
export interface OutboundOffer {
  destination: string
  entry: string
}

/** The entry an administrator is offered after a refused write, or null when the refusal was for another reason. */
export function outboundOffer(error: unknown): OutboundOffer | null {
  const offer = ((error as ApiError | null)?.body as { outbound?: OutboundOffer } | undefined)?.outbound
  return offer && typeof offer.entry === 'string' && typeof offer.destination === 'string' ? offer : null
}

/**
 * Adds an entry to the Gateway's outbound list, keeping the entries it has; an entry already there is not added twice. The list only grows, so it cuts off nothing the list in use does not already
 * cut off: the addition is sent confirmed, and a data source already flagged on the Settings screen does not stop it.
 */
export async function addOutboundEntry(entry: string) {
  const list = await gatewayApi.outbound.get()
  const entries = list.entries ?? []
  if (!entries.includes(entry)) await gatewayApi.outbound.set([...entries, entry], true)
}

/** One data source's file: edit, save (against the version read), test, remove. */
export function DataSourceEditPage({ name, isNew }: { name: string; isNew: boolean }) {
  const queryClient = useQueryClient()
  const navigate = useNavigate()
  const file = useQuery({ queryKey: keys.one(name), queryFn: () => gatewayApi.dataSources.read(name), enabled: !isNew, refetchOnMount: 'always' })   // a republish replaces the grants: the screen opened again inside the 5 s of the query cache must not show the first publish's
  const [draft, setDraft] = useState<string | null>(null)
  const text = draft ?? file.data?.text ?? (isNew ? TEMPLATE(name) : '')
  const [diagnostics, setDiagnostics] = useState<Diagnostic[]>([])
  const [notice, setNotice] = useState<string | null>(null)
  const [unbound, setUnbound] = useState<DataSourceSecretSlot[]>([])
  const save = useMutation({
    mutationFn: () => gatewayApi.dataSources.write(name, text, isNew ? null : file.data?.version ?? null),
    onSuccess: async (result) => {
      setDiagnostics(result.diagnostics)
      setUnbound([])
      setNotice(result.created ? 'Created and in use.' : 'Saved and in use.')
      setDraft(null)
      await queryClient.invalidateQueries({ queryKey: ['gateway'] })
      if (isNew) navigate(`/data-sources/${encodeURIComponent(name)}`)
    },
    onError: (error: unknown) => {
      // a refused write carries the reasons; they are shown against the file, and the banner says only that it was refused
      setNotice(null)
      setDiagnostics(((error as ApiError).body as { diagnostics?: Diagnostic[] } | undefined)?.diagnostics ?? [])
      // plan 30 PB02: a file naming a secret production has not bound is refused with its slots; they are shown below to bind, then the file is saved again
      setUnbound(refusedSlots((error as ApiError).body))
    },
  })
  const isAdmin = useIsAdmin()
  const offer = isAdmin ? outboundOffer(save.error) : null
  // the administrator adds the data source's address to the outbound list on this screen, and the file is saved again at once
  const addHost = useMutation({
    mutationFn: async (entry: string) => { await addOutboundEntry(entry) },
    onSuccess: async () => { await queryClient.invalidateQueries({ queryKey: ['gateway', 'outbound'] }); save.mutate() },
  })
  const test = useMutation({ mutationFn: () => gatewayApi.dataSources.test(name) })
  const remove = useMutation({
    mutationFn: () => gatewayApi.dataSources.remove(name, file.data!.version),
    onSuccess: async () => { await queryClient.invalidateQueries({ queryKey: ['gateway'] }); navigate('/data-sources') },
  })

  return (
    <GatewayShell crumbs={[{ label: 'Data sources', to: '/data-sources' }, { label: name, mono: true, heading: true }]}>
      <div className="pane" data-testid="data-source-edit">
        <ErrorBanner error={file.error ?? addHost.error ?? save.error ?? remove.error ?? test.error} />
        {offer && (
          <div className="row" style={{ gap: 10, marginBottom: 8 }} data-testid="data-source-outbound-offer" data-entry={offer.entry}>
            <span className="hint">{offer.destination} is not on the Gateway&apos;s outbound list.</span>
            <button type="button" className="btn" disabled={addHost.isPending || save.isPending} onClick={() => addHost.mutate(offer.entry)} data-testid="data-source-outbound-add">
              Add {offer.entry} to the outbound list and save
            </button>
          </div>
        )}
        <Diagnostics items={diagnostics} />
        {notice && <div className="hint" data-testid="data-source-notice" style={{ marginBottom: 8 }}>{notice}</div>}
        <textarea className="input mono" rows={22} style={{ width: '100%' }} spellCheck={false} value={text} onChange={(e) => { setDraft(e.target.value); setNotice(null) }} data-testid="data-source-text" />
        <div className="row" style={{ gap: 10, marginTop: 12 }}>
          <button type="button" className="btn btn-primary" disabled={save.isPending} onClick={() => save.mutate()} data-testid="data-source-save">{isNew ? 'Create' : 'Save'}</button>
          {!isNew && <button type="button" className="btn" disabled={test.isPending} onClick={() => test.mutate()} data-testid="data-source-test">Test the connection</button>}
          {!isNew && <button type="button" className="btn" disabled={remove.isPending || !file.data} onClick={() => remove.mutate()} data-testid="data-source-remove">Remove</button>}
        </div>
        <GrantsView grants={file.data?.grants} />
        <PolicyView policy={file.data?.policy} />
        <DataSourceSlotsBox name={name} slots={mergeSecretSlots(file.data?.secret_slots, unbound)} onChanged={() => setUnbound([])} />
        <SecretReferences />
        {test.data && (
          <div className="hint" style={{ marginTop: 10 }} data-testid="data-source-test-result" data-ok={test.data.ok ? 'true' : 'false'}>
            {test.data.ok ? `Connected (${test.data.elapsed_ms} ms).` : `Could not connect: ${test.data.message ?? 'no answer'}`}
          </div>
        )}
      </div>
    </GatewayShell>
  )
}
