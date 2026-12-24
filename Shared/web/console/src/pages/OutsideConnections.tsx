import { useEffect, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { CodeEditor, ErrorBanner, Field, useIsAdmin } from '@dbdatakit/shell'
import type { Diagnostic } from '../agents'
import {
  ANY_HOST_LABEL, KIND_LABEL, MULTILINE_SECRETS, NEW_CHOICES, hostsSummary, canTest, consentReturn, isConnectionName, needsConsent, outsideApi, outsideDetail, refusedDiagnostics, secretLabel, secretProblems, splitSummary, testSummary, webhookChoices, webhookYaml, yamlWebhookFormat,
  type OutsideConnection, type SecretReferences, type WebhookChoices, type WebhookSplit,
} from '../outsideConnections'
import { fieldOptions, fieldValue, formOfText, shown as fieldShown, withField, type FormField, type KindForm, type PickLists } from '../connectionForms'
import { consoleApi, instancesKey } from '../api'
import { loadPicks, testServers } from '../connectionPicks'

const columns = '1.6fr 1fr 3fr 1.4fr'

/**
 * The form of a connection's kind over its file (Design: docs/integrations.md#the-form-of-a-connection): each field writes its key into the same text the editor below shows, so a change in either shows
 * in the other. Nothing is shown while the text does not parse or names a kind edited as text.
 */
export function ConnectionForm({ yaml, references, readOnly, onChange, picks = {} }: { yaml: string; references: SecretReferences; readOnly: boolean; onChange: (yaml: string) => void; picks?: PickLists }) {
  let form: KindForm | null
  try { form = formOfText(yaml) } catch { form = null }
  if (!form) return null
  const change = (f: FormField, typed: string) => onChange(withField(yaml, form, f, typed, references))
  return (
    <div className="row" style={{ gap: 12, flexWrap: 'wrap', alignItems: 'flex-start', marginBottom: 12 }} data-testid="outside-form">
      {form.fields.filter((f) => fieldShown(yaml, f)).map((f) => {
        const key = f.path.join('.')
        const v = fieldValue(yaml, f)
        const testId = `outside-form-${key}`
        const choices = fieldOptions(yaml, f, picks)
        if (f.type === 'bool' || f.type === 'reference')
          return <label key={key} style={{ alignSelf: 'center' }} title={f.hint}><input type="checkbox" checked={v === 'true'} disabled={readOnly} onChange={(e) => change(f, String(e.target.checked))} data-testid={testId} /> {f.label}</label>
        return (
          <Field key={key} label={f.label}>
            {f.type === 'select' || choices
              ? <select className="input" value={v} disabled={readOnly} onChange={(e) => change(f, e.target.value)} data-testid={testId}>{v === '' && <option value="" />}{(choices ?? f.options!).map((o) => <option key={o} value={o}>{o}</option>)}</select>
              : f.type === 'lines'
                ? <textarea className="input mono" rows={Math.max(2, v.split('\n').length)} style={{ minWidth: 360 }} value={v} placeholder={f.placeholder} readOnly={readOnly} onChange={(e) => change(f, e.target.value)} data-testid={testId} />
                : <input className="input" inputMode={f.type === 'number' ? 'numeric' : undefined} value={v} placeholder={f.placeholder} readOnly={readOnly} onChange={(e) => change(f, e.target.value)} data-testid={testId} />}
            {f.hint && <div className="hint" style={{ maxWidth: 420 }}>{f.hint}</div>}
          </Field>
        )
      })}
    </div>
  )
}

/** The label of an open connection on its row: "Reaches any host". Nothing for any other connection. */
export function AnyHostBadge({ connection }: { connection: OutsideConnection }) {
  return connection.reachesAnyHost ? <>{' '}<span className="badge" data-testid="outside-any-host">{ANY_HOST_LABEL}</span></> : null
}

/** What an API connection reaches besides its endpoint's host, under the editor's title: the label of an open connection and where it opens, and the extra, denied and signed-in hosts of its `hosts:` section. */
export function ConnectionHosts({ connection }: { connection: OutsideConnection }) {
  const summary = hostsSummary(connection)
  return (
    <>
      {connection.reachesAnyHost && <div className="page-note" data-testid="outside-editor-any-host"><strong>{ANY_HOST_LABEL}.</strong> It opens only where an administrator allows open connections (on a Runner, <span className="mono">connections.allow_any_host: true</span>); list the addresses the API sends the job to under <span className="mono">hosts.extra</span> instead where you can, such as <span className="mono">https://files.vendor-cdn.net/exports/*</span>.</div>}
      {summary && <div className="page-note" data-testid="outside-hosts">{summary}.</div>}
    </>
  )
}

/**
 * The connections of outside systems the console keeps (plan 27a IX01): an API (kind `http`), a model provider (kind `model-provider`) and the delivery channels' (plan 22a GP18 fold) mail servers (kind `smtp`) and webhooks (`http` with a `webhook:` section), each a `connection/2` file with its address and the *references* of its secrets. A person edits the file as text with the loader's
 * diagnostics (line, code, fix), starts one from a template per kind, and types a secret once: it is kept in the console's secret store and the file holds only its reference. The list shows each connection's kind, address and sign-in, and says in words which secret cannot be read.
 */
export function OutsideConnections() {
  const client = useQueryClient()
  const isAdmin = useIsAdmin()
  const list = useQuery({ queryKey: ['outside-connections'], queryFn: outsideApi.list })
  const [selected, setSelected] = useState<string | null>(null)
  const [yaml, setYaml] = useState('')
  const [problems, setProblems] = useState<Diagnostic[]>([])
  const [newName, setNewName] = useState('')
  const [newChoice, setNewChoice] = useState('http')
  const [pasted, setPasted] = useState('')
  const [marking, setMarking] = useState<{ choices: WebhookChoices; segments: number[]; keys: string[] } | null>(null)
  const [split, setSplit] = useState<WebhookSplit | null>(null)
  const choice = NEW_CHOICES.find((c) => c.id === newChoice) ?? NEW_CHOICES[0]
  const [secrets, setSecrets] = useState<Record<string, string>>({})
  // the references the form writes, as the server made them: from the template of a new connection, then from the saved connection
  const [references, setReferences] = useState<SecretReferences>({})
  const refresh = () => client.invalidateQueries({ queryKey: ['outside-connections'] })
  const connection: OutsideConnection | undefined = list.data?.connections.find((c) => c.name === selected)
  useEffect(() => { if (connection) { setYaml(connection.yaml); setProblems(connection.diagnostics); setReferences(connection.secretReferences) } }, [connection?.name, connection?.yaml]) // eslint-disable-line react-hooks/exhaustive-deps

  const save = useMutation({ mutationFn: () => outsideApi.save(selected!, yaml), onSuccess: (r) => { setProblems(r.diagnostics); refresh() } })
  const check = useMutation({ mutationFn: () => outsideApi.check(selected!, yaml), onSuccess: (r) => setProblems(r.diagnostics) })
  const remove = useMutation({ mutationFn: () => outsideApi.remove(selected!), onSuccess: () => { setSelected(null); refresh() } })
  // a database connection is tested on a Runner; the form picks from what the servers hold (accounts, proxies, sources) and from the databases a test listed
  const instances = useQuery({ queryKey: instancesKey, queryFn: consoleApi.instances.list })
  const runners = testServers(instances.data ?? [])
  const [testServer, setTestServer] = useState('')
  const isDatabase = connection?.kind === 'database'
  const picksQuery = useQuery({ queryKey: ['connection-picks', (instances.data ?? []).map((i) => i.id).join(',')], queryFn: () => loadPicks(instances.data ?? []), enabled: isAdmin && isDatabase && instances.isSuccess })
  const test = useMutation({ mutationFn: () => outsideApi.test(selected!, isDatabase ? testServer || runners[0]?.id : undefined), onSuccess: () => refresh() })
  const picks: PickLists = { ...picksQuery.data, databases: test.data?.databases ?? undefined }
  // the provider's consent page is another site: the person is sent there and the console's callback brings them back to this screen with the outcome in the address
  const returned = consentReturn(window.location.search)
  const authorize = useMutation({ mutationFn: () => outsideApi.authorize(selected!), onSuccess: (r) => window.location.assign(r.url) })
  const disconnect = useMutation({ mutationFn: () => outsideApi.revoke(selected!), onSuccess: () => refresh() })
  const keep = useMutation({ mutationFn: (field: string) => outsideApi.setSecret(selected!, field, secrets[field] ?? '').then(() => field), onSuccess: (field) => { setSecrets((s) => ({ ...s, [field]: '' })); refresh() } })
  const start = useMutation({
    mutationFn: () => outsideApi.template(choice.kind, newName, choice.flavor),
    onSuccess: (r) => { setSelected(newName); setYaml(r.yaml); setReferences(r.secretReferences); setProblems([]); setNewName(''); setSplit(null); setMarking(null) },
  })
  // a pasted webhook address: split on the server (a known service by its pattern, another by what the person marks), the parts kept in the secret store, only the template and the references come back
  const splitWebhook = useMutation({
    mutationFn: (marked?: { pathSegments: number[]; queryKeys: string[] }) => outsideApi.webhook(selected!, { url: pasted, ...marked }),
    onSuccess: (r) => { setSplit(r); setMarking(null); setPasted(''); setYaml(webhookYaml(selected!, r)); setProblems([]); refresh() },
    onError: (e) => {
      const body = (e as { body?: { detected?: boolean } } | null)?.body
      const choices = webhookChoices(pasted)
      if (body?.detected === false && choices) setMarking({ choices, segments: [], keys: [] })
    },
  })
  const isWebhookFile = /^webhook:/m.test(yaml)
  const shown = problems.length > 0 ? problems : refusedDiagnostics(save.error)
  const severityOf = (d: Diagnostic) => (d.severity === 'error' ? 'error' as const : d.severity === 'warning' ? 'warning' as const : 'info' as const)
  const rows = list.data?.connections ?? []

  return (
    <section style={{ marginTop: 24 }} data-testid="outside-connections">
      <div className="page-head">
        <h2 className="page-title" style={{ fontSize: 16 }}>Outside systems, model providers, mail servers and webhooks</h2>
        <span className="page-note">The connections this console keeps: an API, a model provider, a mail server, a webhook. A file names the <em>reference</em> of each secret; the secret is kept in the console&apos;s secret store and is never shown.</span>
      </div>
      <ErrorBanner error={list.error} />
      {returned && <div className="empty" role="status" data-testid="outside-consent-result" data-ok={returned.ok}><strong>{returned.ok ? 'Consent given' : 'Consent not given'}{returned.connection ? ` for ${returned.connection}` : ''}.</strong> {returned.message}</div>}
      {list.isSuccess && rows.length === 0 && <div className="empty" data-testid="outside-none">No connection to an outside system yet.</div>}
      {rows.length > 0 && (
        <div className="card flush" data-testid="outside-rows">
          <div className="grid-head" style={{ gridTemplateColumns: columns, gap: 14 }}><span>Name</span><span>Kind</span><span>Address and sign-in</span><span /></div>
          {rows.map((c) => (
            <div key={c.name} className="grid-row" style={{ gridTemplateColumns: columns, gap: 14 }} data-testid="outside-row" data-name={c.name} data-kind={c.kind ?? ''}>
              <span className="mono">{c.name}</span>
              <span data-testid="outside-kind">{c.kind ? KIND_LABEL[c.kind] ?? c.kind : 'unreadable'}</span>
              <span data-testid="outside-detail">{outsideDetail(c)}<AnyHostBadge connection={c} />{secretProblems(c).length > 0 && <span className="page-note" data-testid="outside-secret-problem">{' '}A secret cannot be read.</span>}</span>
              <span className="row" style={{ gap: 8 }}><button type="button" className="btn" onClick={() => { test.reset(); setSelected(selected === c.name ? null : c.name) }} data-testid="outside-edit">{selected === c.name ? 'Close' : isAdmin ? 'Edit' : 'View'}</button></span>
            </div>
          ))}
        </div>
      )}
      {isAdmin && (
        <form className="row" style={{ gap: 12, alignItems: 'flex-end', flexWrap: 'wrap', marginTop: 12 }} onSubmit={(e) => { e.preventDefault(); if (isConnectionName(newName)) start.mutate() }} data-testid="outside-new">
          <Field label="New connection">
            <input className="input mono" value={newName} onChange={(e) => setNewName(e.target.value)} placeholder="a name, such as crm" data-testid="outside-new-name" />
          </Field>
          <Field label="Kind">
            <select className="input" value={newChoice} onChange={(e) => setNewChoice(e.target.value)} data-testid="outside-new-kind">{NEW_CHOICES.map((c) => <option key={c.id} value={c.id}>{c.label}</option>)}</select>
          </Field>
          <button type="submit" className="btn" disabled={!isConnectionName(newName) || start.isPending} data-testid="outside-new-start">Start from a template</button>
          <span className="page-note" data-testid="outside-new-meaning">{choice.meaning}</span>
        </form>
      )}
      <ErrorBanner error={start.error} />
      {selected && (
        <div className="card" style={{ marginTop: 16 }} data-testid="outside-editor">
          <h3 className="page-title" style={{ fontSize: 15 }}>{`Connection ${selected}`}{connection ? '' : ' (not saved yet)'}</h3>
          {connection && <ConnectionHosts connection={connection} />}
          <ConnectionForm yaml={yaml} references={references} readOnly={!isAdmin} picks={picks} onChange={(v) => { setYaml(v); setProblems([]) }} />
          <CodeEditor value={yaml} language="yaml" onChange={(v) => { setYaml(v); setProblems([]) }} diagnostics={shown.map((d) => ({ line: d.line, column: d.column, message: d.message, severity: severityOf(d) }))} readOnly={!isAdmin} testId="outside-yaml" />
          <div data-testid="outside-diagnostics">{shown.map((d, i) => <div key={i} data-testid="outside-diagnostic" data-severity={d.severity}><span className="mono">{d.code}</span> line {d.line}: {d.message}{d.fix ? ` ${d.fix}` : ''}</div>)}</div>
          {isAdmin && (
            <div className="row" style={{ gap: 8, marginTop: 8 }}>
              <button type="button" className="btn" onClick={() => check.mutate()} data-testid="outside-check">Check</button>
              <button type="button" className="btn btn-primary" onClick={() => save.mutate()} disabled={save.isPending} data-testid="outside-save">Save</button>
              {connection && isDatabase && (
                <select className="input" value={testServer || runners[0]?.id || ''} onChange={(e) => setTestServer(e.target.value)} title="The Runner that opens the connection with the login it holds" data-testid="outside-test-server">
                  {runners.length === 0 && <option value="">no Runner joined</option>}
                  {runners.map((r) => <option key={r.id} value={r.id}>{`on ${r.name}`}</option>)}
                </select>
              )}
              {connection && canTest(connection.kind) && <button type="button" className="btn" onClick={() => test.mutate()} disabled={test.isPending || (isDatabase && runners.length === 0)} data-testid="outside-test">Test</button>}
              {connection && needsConsent(connection) && <button type="button" className="btn" onClick={() => authorize.mutate()} disabled={authorize.isPending} data-testid="outside-authorize">Authorize</button>}
              {connection && needsConsent(connection) && <button type="button" className="btn" onClick={() => disconnect.mutate()} disabled={disconnect.isPending} data-testid="outside-disconnect">Disconnect</button>}
              {connection && <button type="button" className="btn" onClick={() => remove.mutate()} data-testid="outside-remove">Remove</button>}
            </div>
          )}
          {connection && needsConsent(connection) && (
            <div className="page-note" role="status" style={{ marginTop: 8 }} data-testid="outside-health" data-ok={connection.health?.ok ?? ''}>
              {connection.health ? `${connection.health.ok ? 'Healthy' : 'Unhealthy'}: ${connection.health.message}` : 'Not tried yet: press Authorize to give consent, then Test.'}
            </div>
          )}
          {disconnect.data && <div className="empty" role="status" data-testid="outside-disconnect-result" style={{ marginTop: 8 }}>{disconnect.data.message}</div>}
          {test.data && (
            <div className="empty" role="status" data-testid="outside-test-result" data-ok={test.data.ok} data-signin={test.data.signIn} style={{ marginTop: 8 }}>
              <strong>{testSummary(test.data)}</strong> {test.data.message}
              {test.data.databases && test.data.databases.length > 0 && <div className="hint" data-testid="outside-test-databases">The login can open {test.data.databases.join(', ')}. Pick one under Database; another database on this server is another connection.</div>}
            </div>
          )}
          {isAdmin && isWebhookFile && (
            <div style={{ marginTop: 12 }} data-testid="outside-webhook">
              <strong>Paste the webhook&apos;s address</strong>
              <div className="page-note">It is split into the part that stays visible in the file and the secret parts (a token, a signature), which are kept in the secret store. Only the template is shown afterwards.</div>
              <form className="row" style={{ gap: 8, marginTop: 4 }} onSubmit={(e) => { e.preventDefault(); if (pasted.trim()) splitWebhook.mutate(undefined) }}>
                <input type="password" autoComplete="off" className="input" style={{ minWidth: 360 }} value={pasted} onChange={(e) => { setPasted(e.target.value); setMarking(null) }} placeholder="https://hooks.slack.com/services/..." data-testid="outside-webhook-url" />
                <button type="submit" className="btn" disabled={!pasted.trim() || splitWebhook.isPending} data-testid="outside-webhook-split">Split and keep the secret parts</button>
              </form>
              {marking && (
                <div className="empty" style={{ marginTop: 8 }} data-testid="outside-webhook-marking">
                  The editor does not know this service. Tick what is secret (the values are not shown here):
                  <div>{Array.from({ length: marking.choices.pathSegments }, (_, i) => (
                    <label key={i} style={{ marginRight: 12 }}><input type="checkbox" checked={marking.segments.includes(i)} onChange={(e) => setMarking({ ...marking, segments: e.target.checked ? [...marking.segments, i] : marking.segments.filter((x) => x !== i) })} data-testid={`outside-webhook-segment-${i}`} /> path segment {i + 1}</label>
                  ))}</div>
                  <div>{marking.choices.queryKeys.map((k) => (
                    <label key={k} style={{ marginRight: 12 }}><input type="checkbox" checked={marking.keys.includes(k)} onChange={(e) => setMarking({ ...marking, keys: e.target.checked ? [...marking.keys, k] : marking.keys.filter((x) => x !== k) })} data-testid={`outside-webhook-key-${k}`} /> query value <span className="mono">{k}</span></label>
                  ))}</div>
                  <button type="button" className="btn" style={{ marginTop: 6 }} disabled={marking.segments.length + marking.keys.length === 0 || splitWebhook.isPending} onClick={() => splitWebhook.mutate({ pathSegments: marking.segments, queryKeys: marking.keys })} data-testid="outside-webhook-split-chosen">Keep the ticked parts as secrets</button>
                </div>
              )}
              {split && (
                <div className="hint" role="status" style={{ marginTop: 8 }} data-testid="outside-webhook-detected" data-service={split.service}>
                  {splitSummary(split)}
                  {split.format && yamlWebhookFormat(yaml) !== null && yamlWebhookFormat(yaml) !== split.format && <span className="error" data-testid="outside-webhook-mismatch"> The file says format {yamlWebhookFormat(yaml)}, which is not what {split.service} takes.</span>}
                  {' '}Save the file to keep it.
                </div>
              )}
            </div>
          )}
          {connection && connection.secrets.map((s) => (
            <div key={s.path} style={{ marginTop: 10 }} data-testid="outside-secret" data-field={s.field} data-available={s.available}>
              <strong>{secretLabel(s.field, s.path)}</strong> <span className="mono">{s.reference}</span>: {s.available ? 'it can be read.' : s.problem ?? 'not set.'}
              {isAdmin && s.keptHere && (
                <form className="row" style={{ gap: 8, marginTop: 4 }} onSubmit={(e) => { e.preventDefault(); if (secrets[s.field]) keep.mutate(s.field) }}>
                  {MULTILINE_SECRETS.has(s.field)
                    ? <textarea autoComplete="off" spellCheck={false} className="input mono" rows={4} style={{ minWidth: 420 }} value={secrets[s.field] ?? ''} onChange={(e) => setSecrets((all) => ({ ...all, [s.field]: e.target.value }))}
                      placeholder="paste it; it is kept in the secret store and not shown again" data-testid="outside-secret-input" />
                    : <input type="password" autoComplete="off" className="input" style={{ minWidth: 320 }} value={secrets[s.field] ?? ''} onChange={(e) => setSecrets((all) => ({ ...all, [s.field]: e.target.value }))}
                      placeholder="type it; it is kept in the secret store and not shown again" data-testid="outside-secret-input" />}
                  <button type="submit" className="btn" disabled={!secrets[s.field]} data-testid="outside-secret-save">Keep it</button>
                </form>
              )}
            </div>
          ))}
          <ErrorBanner error={check.error ?? remove.error ?? keep.error ?? test.error ?? authorize.error ?? disconnect.error ?? (marking ? null : splitWebhook.error)} />
        </div>
      )}
    </section>
  )
}
