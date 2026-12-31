import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ErrorBanner } from '@dbdatakit/shell'
import { gatewayApi } from '../api'
import type { Diagnostic, SettingsWritten } from '../types'
import { placeOf, restartText } from '../settings'
import { upstreamEdit, upstreamForm, type UpstreamForm } from './upstream'

export interface UpstreamSignInViewProps {
  form: UpstreamForm
  dirty: boolean
  busy: boolean
  note: string
  refusal: { message: string; diagnostics: Diagnostic[] } | null
  saved: SettingsWritten | null
  onForm: (form: UpstreamForm) => void
  onNote: (note: string) => void
  onSave: () => void
}

const field = { display: 'grid', gap: 4, maxWidth: 560 } as const

/** How people sign in to the identity home besides its own accounts: Windows and Entra ID. Draws what it is given. */
export function UpstreamSignInView(p: UpstreamSignInViewProps) {
  const put = (change: Partial<UpstreamForm>) => p.onForm({ ...p.form, ...change })
  return (
    <form className="card" data-testid="identity-upstream-card" style={{ display: 'grid', gap: 12, marginBottom: 24 }} onSubmit={(e) => { e.preventDefault(); p.onSave() }}>
      <label><input type="checkbox" checked={p.form.windows} onChange={(e) => put({ windows: e.target.checked })} data-testid="identity-windows-on" /> Sign in with Windows</label>
      {p.form.windows && (
        <>
          <label style={field}>Kerberos account
            <input className="input" value={p.form.kerberosAccount} onChange={(e) => put({ kerberosAccount: e.target.value })} data-testid="identity-windows-account" />
            <span className="hint">On Linux, the account under Secrets whose keytab holds the home&apos;s service principal. Leave empty when the Gateway runs on Windows, or under the host service on a Windows machine.</span>
          </label>
          <label style={field}>Domain controllers
            <input className="input" value={p.form.controllers} onChange={(e) => put({ controllers: e.target.value })} data-testid="identity-windows-ldap" />
            <span className="hint">On Linux, where the groups of a signed-in person are read over LDAPS, for example dc1.corp.example.com. Leave empty when the Gateway runs on Windows, or under the host service on a Windows machine.</span>
          </label>
        </>
      )}
      <label><input type="checkbox" checked={p.form.entra} onChange={(e) => put({ entra: e.target.checked })} data-testid="identity-entra-on" /> Sign in with Microsoft Entra ID</label>
      {p.form.entra && (
        <>
          <label style={field}>Tenant
            <input className="input" value={p.form.tenant} onChange={(e) => put({ tenant: e.target.value })} data-testid="identity-entra-tenant" />
            <span className="hint">The tenant id, or the tenant&apos;s issuer address.</span>
          </label>
          <label style={field}>Application (client) id
            <input className="input" value={p.form.clientId} onChange={(e) => put({ clientId: e.target.value })} data-testid="identity-entra-client" />
          </label>
          <label style={field}>Client secret
            <input className="input mono" value={p.form.clientSecret} placeholder="vault:corp/identity/entra#client-secret" onChange={(e) => put({ clientSecret: e.target.value })} data-testid="identity-entra-secret" />
            <span className="hint">A vault: reference the Gateway reads through one of its vault connections. The secret itself is never typed here.</span>
          </label>
          <label><input type="checkbox" checked={p.form.trustEmail} onChange={(e) => put({ trustEmail: e.target.checked })} data-testid="identity-entra-trust-email" /> Join a first Entra sign-in to the account with the same address
            <span className="hint">Turn on only for a tenant whose administrator controls the addresses.</span>
          </label>
        </>
      )}
      <input className="input" placeholder="why (kept with the change)" value={p.note} onChange={(e) => p.onNote(e.target.value)} data-testid="identity-upstream-note" />
      <div><button type="submit" className="btn btn-primary" disabled={!p.dirty || p.busy} data-testid="identity-upstream-save">Save</button></div>
      {p.refusal && (
        <div className="hint" role="alert" data-testid="identity-upstream-refusal">
          {p.refusal.message}
          {p.refusal.diagnostics.map((d, i) => <div key={i} className="mono">{d.code} {d.message} ({placeOf(d)})</div>)}
        </div>
      )}
      {p.saved && <div role="status" data-testid="identity-upstream-saved">{p.saved.changed.length === 0 ? 'Nothing changed.' : restartText(p.saved.restart_keys, true)}</div>}
    </form>
  )
}

type ApiError = Error & { status?: number; body?: { detail?: { diagnostics?: Diagnostic[] }; problems?: string[] } }

/** Reads server.yaml, holds the form and writes it through the Gateway's own settings calls, which check, record and audit the change. */
export function UpstreamSignInCard() {
  const client = useQueryClient()
  const file = useQuery({ queryKey: ['gateway', 'settings'], queryFn: gatewayApi.settings.read, retry: false, refetchOnWindowFocus: false })
  const text = file.data?.text
  const read = useQuery({ queryKey: ['gateway', 'settings', 'check', text], queryFn: () => gatewayApi.settings.check(text!), enabled: text !== undefined, retry: false, refetchOnWindowFocus: false })
  const [draft, setDraft] = useState<UpstreamForm | null>(null)
  const [note, setNote] = useState('')
  const [refusal, setRefusal] = useState<UpstreamSignInViewProps['refusal']>(null)
  const [saved, setSaved] = useState<SettingsWritten | null>(null)
  const held = read.data ? upstreamForm(read.data.fields) : null
  const save = useMutation({
    mutationFn: async () => {
      const changed = await gatewayApi.settings.edit(text!, upstreamEdit(draft!, held!))
      return gatewayApi.settings.write(changed, file.data?.version ?? null, note)
    },
    onMutate: () => { setRefusal(null); setSaved(null) },
    onSuccess: async (written) => {
      setSaved(written)
      setNote('')
      await client.invalidateQueries({ queryKey: ['gateway', 'settings'] })
      await client.invalidateQueries({ queryKey: ['gateway', 'history'] })
      setDraft(null)
    },
    onError: async (error: ApiError) => {
      if (error.status === 409) {
        setRefusal({ message: 'server.yaml changed since this page read it. It has been read again; check the fields and save.', diagnostics: [] })
        await client.invalidateQueries({ queryKey: ['gateway', 'settings'] })
        return
      }
      setRefusal({ message: error.message, diagnostics: error.body?.detail?.diagnostics ?? [] })
    },
  })
  if (file.error || read.error) return <ErrorBanner error={file.error ?? read.error} />
  if (!held) return <div className="card" style={{ marginBottom: 24 }}><div className="empty">Reading server.yaml.</div></div>
  return (
    <UpstreamSignInView form={draft ?? held} dirty={draft !== null} busy={save.isPending} note={note} refusal={refusal} saved={saved}
      onForm={(form) => { setDraft(form); setSaved(null) }} onNote={setNote} onSave={() => save.mutate()} />
  )
}
