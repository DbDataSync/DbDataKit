import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ErrorBanner } from './ErrorBanner'
import { Field } from './Field'
import {
  emptyKerberosForm, kerberosExpiry, kerberosFormProblem, kerberosList,
  type KerberosAccountForm, type KerberosAccountItem, type KerberosAccountsApi, type KerberosCheckResult,
} from './kerberosAccountForm'

export interface KerberosAccountsViewProps {
  /** Undefined while it is not known. */
  accounts: KerberosAccountItem[] | undefined
  loading: boolean
  error: unknown
  canEdit: boolean
  form: KerberosAccountForm
  busy: boolean
  /** The last check's answer per account name. */
  checks: Record<string, KerberosCheckResult>
  /** The account a person is about to delete, for the confirmation. */
  removing: string | null
  onForm: (form: KerberosAccountForm) => void
  onSave: () => void
  onCheck: (name: string) => void
  /** Fills the form with an account's description, to enter its new password. */
  onRenew: (account: KerberosAccountItem) => void
  onAskRemove: (name: string | null) => void
  onRemove: (name: string) => void
  now?: Date
}

/** A service's Kerberos accounts without their calls: the list with check, new password and delete, and the form that makes one. Hook-free so a test can draw it and press its buttons. */
export function KerberosAccountsView(p: KerberosAccountsViewProps) {
  const problem = kerberosFormProblem(p.form)
  const field = (key: keyof KerberosAccountForm, label: string, placeholder: string, type = 'text') => (
    <Field label={label} style={{ flex: '1 1 200px' }}>
      <input className="input" type={type} placeholder={placeholder} value={p.form[key]} autoComplete={type === 'password' ? 'new-password' : 'off'}
        onChange={(e) => p.onForm({ ...p.form, [key]: e.target.value })} data-testid={`kerberos-${key}`} aria-label={label} />
    </Field>
  )
  return (
    <div className="card" data-testid="kerberos-accounts">
      <div className="card-body">
        <div className="card-title">Kerberos accounts</div>
        <div className="hint">Domain accounts this service signs in as. The password is used once to make the account's AES keys, which are kept here as a keytab; the password is not kept. Every use of a keytab is on the audit.</div>
        <ErrorBanner error={p.error} />
        {p.loading && <div className="empty" data-testid="kerberos-loading">Loading...</div>}
        {p.accounts && p.accounts.length === 0 && <div className="empty" data-testid="kerberos-none">This service has no Kerberos account.</div>}
        {p.accounts && p.accounts.length > 0 && (
          <table className="table" data-testid="kerberos-list">
            <thead><tr><th>Name</th><th>Principal</th><th>Keys</th><th>Password</th><th /></tr></thead>
            <tbody>
              {p.accounts.map((a) => {
                const check = p.checks[a.name]
                return (
                  <tr key={a.name} data-testid="kerberos-account" data-name={a.name}>
                    <td><code>{a.name}</code></td>
                    <td>
                      {a.principal}
                      {a.spns.length > 0 && <div className="hint">{a.spns.join(', ')}</div>}
                      <div className="hint">{a.kdcs.length > 0 ? `KDC ${a.kdcs.join(', ')}` : 'KDCs found by DNS'}</div>
                    </td>
                    <td>{a.encryption_types.join(', ')}, key version {a.key_version}</td>
                    <td data-testid="kerberos-expiry">{kerberosExpiry(a.password_expires, p.now)}<div className="hint">by {a.created_by}, {a.created.slice(0, 10)}</div></td>
                    <td>
                      {check && <div className={check.ok ? 'hint' : 'field-error'} data-testid="kerberos-check-result" data-ok={check.ok}>{check.message}</div>}
                      {p.canEdit && p.removing !== a.name && (
                        <span className="row" style={{ gap: 8 }}>
                          <button type="button" className="btn btn-sm" disabled={p.busy} onClick={() => p.onCheck(a.name)} data-testid="kerberos-check">Check</button>
                          <button type="button" className="btn btn-sm" disabled={p.busy} onClick={() => p.onRenew(a)} data-testid="kerberos-renew">New password</button>
                          <button type="button" className="btn btn-sm btn-danger" disabled={p.busy} onClick={() => p.onAskRemove(a.name)} data-testid="kerberos-remove">Delete</button>
                        </span>
                      )}
                      {p.removing === a.name && (
                        <span className="row" style={{ gap: 8 }} data-testid="kerberos-remove-ask">
                          <span className="hint">The keytab is deleted; connections that name {a.name} stop signing in.</span>
                          <button type="button" className="btn btn-sm" onClick={() => p.onAskRemove(null)} data-testid="kerberos-remove-cancel">Keep it</button>
                          <button type="button" className="btn btn-sm btn-danger" disabled={p.busy} onClick={() => p.onRemove(a.name)} data-testid="kerberos-remove-go">Delete it</button>
                        </span>
                      )}
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        )}
        {p.canEdit ? (
          <div style={{ marginTop: 12 }} data-testid="kerberos-form">
            <div className="hint">An account with the same name is replaced: enter its new password here after the domain changed it.</div>
            <div className="row" style={{ gap: 8, flexWrap: 'wrap' }}>
              {field('name', 'Name', 'etl')}
              {field('account', 'Account', 'svc-etl')}
              {field('domain', 'Domain', 'corp.example.com')}
              {field('password', 'Password', '', 'password')}
            </div>
            <div className="row" style={{ gap: 8, flexWrap: 'wrap' }}>
              {field('kdcs', 'KDCs (optional)', 'found by DNS when empty')}
              {field('spns', 'Service names (optional)', 'HTTP/app.corp.example.com')}
            </div>
            {problem && <div className="hint" data-testid="kerberos-problem">{problem}</div>}
            <button type="button" className="btn btn-primary btn-sm" disabled={problem !== null || p.busy} onClick={p.onSave} data-testid="kerberos-save">Make the keytab</button>
          </div>
        ) : (
          <div className="hint" data-testid="kerberos-why">Changing the Kerberos accounts needs the admin role on this service.</div>
        )}
      </div>
    </div>
  )
}

/**
 * A service's Kerberos accounts (the Runner's or the Gateway's): an administrator enters an account, its domain and its password once and the service
 * keeps the keytab made from it. The password leaves the form when it is sent, whatever the answer.
 */
export function KerberosAccounts({ api, canEdit, queryKey }: { api: KerberosAccountsApi; canEdit: boolean; queryKey: string }) {
  const client = useQueryClient()
  const key = ['kerberos-accounts', queryKey]
  const accounts = useQuery({ queryKey: key, queryFn: api.list, enabled: canEdit, staleTime: 0 })
  const [form, setForm] = useState<KerberosAccountForm>(emptyKerberosForm)
  const [checks, setChecks] = useState<Record<string, KerberosCheckResult>>({})
  const [removing, setRemoving] = useState<string | null>(null)
  const refresh = () => client.invalidateQueries({ queryKey: key })
  const save = useMutation({
    mutationFn: (f: KerberosAccountForm) => api.set(f.name.trim(), { account: f.account.trim(), domain: f.domain.trim(), password: f.password, kdcs: kerberosList(f.kdcs), spns: kerberosList(f.spns) }),
    onSuccess: () => { setForm(emptyKerberosForm); void refresh() },
  })
  const check = useMutation({ mutationFn: (name: string) => api.check(name).then((r) => [name, r] as const), onSuccess: ([name, r]) => setChecks((c) => ({ ...c, [name]: r })) })
  const remove = useMutation({ mutationFn: (name: string) => api.remove(name), onSuccess: () => { setRemoving(null); void refresh() } })
  return (
    <KerberosAccountsView
      accounts={accounts.data}
      loading={accounts.isLoading}
      error={accounts.error ?? save.error ?? check.error ?? remove.error}
      canEdit={canEdit}
      form={form}
      busy={save.isPending || check.isPending || remove.isPending}
      checks={checks}
      removing={removing}
      onForm={setForm}
      onSave={() => {
        const sent = form
        // the password is not kept in the page once it is sent, whether the service takes it or not
        setForm({ ...form, password: '' })
        save.mutate(sent)
      }}
      onCheck={(name) => check.mutate(name)}
      onRenew={(a) => setForm({ name: a.name, account: a.account, domain: a.domain, password: '', kdcs: a.kdcs.join('\n'), spns: a.spns.join('\n') })}
      onAskRemove={setRemoving}
      onRemove={(name) => remove.mutate(name)}
    />
  )
}
