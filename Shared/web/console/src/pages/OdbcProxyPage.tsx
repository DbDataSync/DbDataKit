import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ErrorBanner, Field, useIsAdmin } from '@dbdatakit/shell'
import type { InstanceSummary } from '../api'
import { ConsoleShell } from '../ConsoleShell'
import { auditLine, bitsOf, isSourceName, loginReference, loginsIn, proxyApi, withPasswordKey, type ProxySource, type ProxyTestResult } from '../odbcProxy'

/** The source being edited: a new one has no version. */
interface Draft { name: string; connectionString: string; version: string | null; logins: Record<string, string> }

const emptyDraft: Draft = { name: '', connectionString: '', version: null, logins: {} }

/**
 * An ODBC proxy's screen in the console: the sources it serves, each with its connection string and whether the proxy holds each login it names, an editor that publishes a source to the proxy
 * (the password is typed here once and goes only to the proxy's own store), a Test that signs in with the source's login, and the proxy's audit of changes and reads. Every call goes through the
 * console's relay as the signed-in person; the proxy decides and records each.
 * Design: docs/odbc-proxy.md#its-sources
 */
export function OdbcProxyPage({ server }: { server: InstanceSummary }) {
  const client = useQueryClient()
  const isAdmin = useIsAdmin()
  const sources = useQuery({ queryKey: ['proxy-sources', server.id], queryFn: () => proxyApi.sources(server.id) })
  const audit = useQuery({ queryKey: ['proxy-audit', server.id], queryFn: () => proxyApi.audit(server.id), enabled: isAdmin })
  const [draft, setDraft] = useState<Draft | null>(null)
  const [tested, setTested] = useState<Record<string, ProxyTestResult>>({})
  const refresh = () => {
    void client.invalidateQueries({ queryKey: ['proxy-sources', server.id] })
    void client.invalidateQueries({ queryKey: ['proxy-audit', server.id] })
  }
  const save = useMutation({
    mutationFn: (d: Draft) => proxyApi.save(server.id, d.name, d.connectionString, d.version, d.logins),
    onSuccess: () => { setDraft(null); refresh() },
  })
  const remove = useMutation({ mutationFn: (name: string) => proxyApi.remove(server.id, name), onSuccess: refresh })
  const test = useMutation({
    mutationFn: (name: string) => proxyApi.test(server.id, name).then((result) => ({ name, result })),
    onSuccess: ({ name, result }) => { setTested((t) => ({ ...t, [name]: result })); refresh() },
  })

  const edit = (source: ProxySource) => setDraft({ name: source.name, connectionString: source.connection_string ?? '', version: source.version, logins: {} })
  const logins = draft ? loginsIn(draft.name, draft.connectionString) : []
  const nameProblem = draft && draft.version === null && draft.name !== '' && !isSourceName(draft.name) ? 'A name is a letter, then letters, digits, ".", "_" or "-" (at most 64).' : null

  return (
    <ConsoleShell crumbs={[{ label: 'Servers', to: '/instances' }, { label: server.name }]}
      actions={isAdmin ? <button className="btn" data-testid="proxy-new" onClick={() => setDraft(emptyDraft)}>New source</button> : undefined}>
      <div className="pane" data-testid="proxy-page">
        <div className="page-note" data-testid="proxy-bits">
          This ODBC proxy reads through the machine's {bitsOf(server.product)} ODBC drivers. A source's login is kept in the proxy's own secret store; the console keeps no copy.
        </div>
        <ErrorBanner error={sources.error ?? save.error ?? remove.error ?? test.error} />
        <table className="table" data-testid="proxy-sources">
          <thead><tr><th>Source</th><th>Connection string</th><th>Logins</th><th /></tr></thead>
          <tbody>
            {(sources.data?.sources ?? []).map((s) => (
              <tr key={s.name} data-testid={`proxy-source-${s.name}`}>
                <td className="mono">{s.name}</td>
                <td className="mono">{s.connection_string}</td>
                <td>
                  {s.logins.length === 0 ? 'none' : s.logins.map((l) => (
                    <div key={l.reference} data-testid={`proxy-login-${s.name}`}>{l.held ? 'held' : 'missing'}: <span className="mono">{l.reference}</span></div>
                  ))}
                  {s.problems.map((p) => <div key={p} className="error-text">{p}</div>)}
                  {tested[s.name] && (
                    <div data-testid={`proxy-test-${s.name}`} className={tested[s.name]!.ok ? undefined : 'error-text'}>
                      {tested[s.name]!.ok ? `Signed in: ${tested[s.name]!.product ?? 'the database'} ${tested[s.name]!.version ?? ''}` : `${tested[s.name]!.message} [${tested[s.name]!.code}]`}
                    </div>
                  )}
                </td>
                <td>
                  {isAdmin && <>
                    <button className="btn" data-testid={`proxy-edit-${s.name}`} onClick={() => edit(s)}>Edit</button>{' '}
                    <button className="btn" data-testid={`proxy-test-button-${s.name}`} onClick={() => test.mutate(s.name)}>Test</button>{' '}
                    <button className="btn" data-testid={`proxy-remove-${s.name}`} onClick={() => { if (window.confirm(`Remove ${s.name} and its logins from the proxy?`)) remove.mutate(s.name) }}>Remove</button>
                  </>}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
        {sources.data && sources.data.sources.length === 0 && <div className="empty" data-testid="proxy-none">The proxy serves no source yet.</div>}

        {draft && (
          <div className="card" data-testid="proxy-editor">
            <Field label="Name">
              <input data-testid="proxy-editor-name" value={draft.name} disabled={draft.version !== null} onChange={(e) => setDraft({ ...draft, name: e.target.value })} />
            </Field>
            {nameProblem && <div className="error-text">{nameProblem}</div>}
            <Field label="ODBC connection string">
              <textarea data-testid="proxy-editor-connection-string" rows={3} value={draft.connectionString} onChange={(e) => setDraft({ ...draft, connectionString: e.target.value })} />
            </Field>
            <div className="page-note">
              Write each credential as a reference into the proxy's store, such as <span className="mono">PWD={loginReference(draft.name || '<name>')}</span>, and type the password below.{' '}
              <button className="btn" data-testid="proxy-editor-add-password" disabled={!isSourceName(draft.name)} onClick={() => setDraft({ ...draft, connectionString: withPasswordKey(draft.name, draft.connectionString) })}>Add a password</button>
            </div>
            {logins.map((reference) => (
              <Field key={reference} label={reference}>
                <input type="password" autoComplete="new-password" data-testid={`proxy-editor-login-${reference.split(':').slice(5).join(':') || 'password'}`}
                  placeholder={draft.version ? 'leave empty to keep the one the proxy holds' : ''}
                  value={draft.logins[reference] ?? ''} onChange={(e) => setDraft({ ...draft, logins: { ...draft.logins, [reference]: e.target.value } })} />
              </Field>
            ))}
            <button className="btn primary" data-testid="proxy-editor-save" disabled={!isSourceName(draft.name) || draft.connectionString.trim() === '' || save.isPending} onClick={() => save.mutate(draft)}>Publish to the proxy</button>{' '}
            <button className="btn" data-testid="proxy-editor-cancel" onClick={() => setDraft(null)}>Cancel</button>
          </div>
        )}

        {isAdmin && (
          <div className="card" data-testid="proxy-audit">
            <h3>Audit</h3>
            <ErrorBanner error={audit.error} />
            {(audit.data?.entries ?? []).slice().reverse().map((e, i) => (
              <div key={`${e.at}-${i}`} data-testid="proxy-audit-line"><span className="mono">{e.at}</span> {auditLine(e)}</div>
            ))}
          </div>
        )}
      </div>
    </ConsoleShell>
  )
}
