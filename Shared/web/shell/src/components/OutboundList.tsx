import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ErrorBanner } from './ErrorBanner'

/** A destination the server added to its own list (`GET {prefix}/outbound`): the console it joined, its telemetry endpoint. */
export interface OutboundAddition {
  reason: string
  destination: string
}

/** A connection of the server that the list leaves out, or whose secret names another address than the one stored with it. */
export interface OutboundConnectionProblem {
  connection: string
  destination: string | null
  problem: string
}

/**
 * `GET {prefix}/outbound`: the group's list and the destinations this instance added for its own work. `entries` is null when the group has no list (it connects anywhere); `connections` are the server's
 * connections the list leaves out (absent from a server that has none to check).
 */
export interface OutboundState {
  restricted: boolean
  entries: string[] | null
  additions: OutboundAddition[]
  connections?: OutboundConnectionProblem[]
}

/**
 * The calls of a server's outbound list: read it, and write it (an administrator's). `null` removes the list, so the server connects anywhere; `confirm` accepts that the list cuts off connections.
 * `check` (a server with connections) names the connections a list would cut off, before anything is stored.
 */
export interface OutboundListApi {
  get: () => Promise<OutboundState>
  set: (entries: string[] | null, confirm?: boolean) => Promise<OutboundState>
  check?: (entries: string[] | null) => Promise<{ cut_off: OutboundConnectionProblem[] }>
}

const PORTS: Record<string, number | undefined> = { http: 80, https: 443, ssh: 22, git: 9418, tcp: undefined }

/**
 * What is wrong with one entry, in words, or null when the server would take it: `scheme://host[:port]` with the scheme http, https, ssh, git or tcp (which needs a port), a host that is a name, an address
 * or `*.suffix`, and no path, query or login. The server checks again and names the entry when it refuses one.
 */
export function outboundEntryProblem(entry: string): string | null {
  const text = entry.trim()
  const sep = text.indexOf('://')
  if (sep <= 0) return `${text} has no scheme: write https://host, ssh://host or tcp://host:port.`
  const scheme = text.slice(0, sep).toLowerCase()
  if (!(scheme in PORTS)) return `${text} has the scheme ${scheme}, which is none of http, https, ssh, git, tcp.`
  const rest = text.slice(sep + 3)
  if (rest.length === 0 || /[/?#@\s]/.test(rest)) return `${text} holds more than a host and a port (no path, query, login or space).`
  let host = rest
  let port: string | null = null
  if (rest.startsWith('[')) {
    const close = rest.indexOf(']')
    if (close < 0) return `${text} has an IPv6 address with no closing bracket.`
    host = rest.slice(1, close)
    if (close + 1 < rest.length) {
      if (rest[close + 1] !== ':') return `${text} has text after the address.`
      port = rest.slice(close + 2)
    }
  } else {
    const colon = rest.lastIndexOf(':')
    if (colon >= 0) { host = rest.slice(0, colon); port = rest.slice(colon + 1) }
  }
  const wildcard = host.startsWith('*.')
  const name = wildcard ? host.slice(2) : host
  if (name.length === 0 || name.includes('*') || name.includes('..') || (wildcard && !name.includes('.'))) return `${text} has ${wildcard ? 'a wildcard that is not *.name.suffix' : 'no host'}.`
  if (port === null) return PORTS[scheme] === undefined ? `${text} needs a port: tcp has no default.` : null
  const n = /^\d+$/.test(port) ? Number(port) : NaN
  return n >= 1 && n <= 65535 ? null : `${text} has a port that is not a number from 1 to 65535.`
}

/** The entries of the text box: one a line, blank lines and spaces left out. */
export function outboundEntries(text: string): string[] {
  return text.split(/\r?\n/).map((l) => l.trim()).filter((l) => l.length > 0)
}

export interface OutboundListViewProps {
  /** What the server is called in the card's sentences: `the Runner`, `the Workspace`. */
  server: string
  state: OutboundState | null
  loading: boolean
  error: unknown
  canEdit: boolean
  /** The form: whether the list limits the server, and the entries, one a line. */
  restricted: boolean
  text: string
  busy: boolean
  /** What the last save did, shown until the next change. */
  done: string | null
  /** The connections the list being saved would cut off, while the administrator is asked to confirm; null otherwise. */
  cutOff: OutboundConnectionProblem[] | null
  onRestricted: (restricted: boolean) => void
  onText: (text: string) => void
  onSave: () => void
  onConfirm: () => void
  onCancel: () => void
}

/** The outbound list of one server without its calls: the setting as a form, the destinations the server added itself, and the save. Hook-free so a test can draw it and press its buttons. */
export function OutboundListView(p: OutboundListViewProps) {
  const entries = outboundEntries(p.text)
  const problems = p.restricted ? entries.map(outboundEntryProblem).filter((x): x is string => x !== null) : []
  return (
    <div className="card" data-testid="outbound-list">
      <div className="card-body">
        <div className="card-title">Outbound list</div>
        <div className="hint">The places {p.server}&apos;s own process may connect to. A connection to any other address is refused before it opens, and the refusal is written to the audit.</div>
        <ErrorBanner error={p.error} />
        {p.loading && <div className="empty" data-testid="outbound-loading">Loading…</div>}
        {p.state && (
          <>
            <div className="hint" data-testid="outbound-now" data-restricted={p.state.restricted}>
              {p.state.restricted
                ? `The group's list has ${p.state.entries?.length ?? 0} destination${(p.state.entries?.length ?? 0) === 1 ? '' : 's'}; ${p.server} connects only to them and to the destinations it adds itself.`
                : `The group has no outbound list: ${p.server} connects anywhere.`}
            </div>
            {(p.state.connections ?? []).length > 0 && (
              <div className="banner" role="alert" style={{ marginTop: 6 }} data-testid="outbound-connections">
                <div>Connections the list leaves out are refused:</div>
                {p.state.connections!.map((c) => (
                  <div key={c.connection} data-testid="outbound-connection" data-connection={c.connection}><strong>{c.connection}</strong>{c.destination ? <> (<code>{c.destination}</code>)</> : null}: {c.problem}</div>
                ))}
              </div>
            )}
            <fieldset disabled={!p.canEdit || p.busy} style={{ border: 0, padding: 0, margin: '8px 0 0' }}>
              <label className="row" style={{ gap: 6 }}>
                <input type="radio" name="outbound-mode" checked={!p.restricted} onChange={() => p.onRestricted(false)} data-testid="outbound-mode-any" />
                <span>Connect anywhere</span>
              </label>
              <label className="row" style={{ gap: 6 }}>
                <input type="radio" name="outbound-mode" checked={p.restricted} onChange={() => p.onRestricted(true)} data-testid="outbound-mode-listed" />
                <span>Connect only to the destinations listed here</span>
              </label>
              {p.restricted && (
                <>
                  <textarea className="input mono" rows={6} style={{ width: '100%', marginTop: 6 }} value={p.text} onChange={(e) => p.onText(e.target.value)}
                    placeholder={'https://api.nuget.org\nssh://github.com\ntcp://db.internal:5432'} aria-label="Outbound destinations, one a line" data-testid="outbound-entries" />
                  <div className="hint">One destination a line: scheme://host[:port]. The scheme gives the port its default (https 443, ssh 22); tcp needs a port. A host may be *.example.com.{entries.length === 0 ? ' An empty list lets the server connect only to the destinations it added itself.' : ''}</div>
                </>
              )}
            </fieldset>
            {problems.map((problem) => <div key={problem} className="hint" data-testid="outbound-problem">{problem}</div>)}
            {p.state.additions.length > 0 && (
              <div style={{ marginTop: 8 }} data-testid="outbound-additions">
                <div className="hint">Added by the service for its own work, on this instance; they are not stored in the list:</div>
                {p.state.additions.map((a) => (
                  <div key={`${a.reason}/${a.destination}`} className="row" style={{ gap: 8 }} data-testid="outbound-addition" data-destination={a.destination}>
                    <code>{a.destination}</code><span className="hint">added by the service: {a.reason}</span>
                  </div>
                ))}
              </div>
            )}
            {p.cutOff && (
              <div className="banner" role="alert" style={{ marginTop: 8 }} data-testid="outbound-confirm-ask">
                <div>This list cuts off {p.cutOff.length} connection{p.cutOff.length === 1 ? '' : 's'}; {p.cutOff.length === 1 ? 'it is' : 'they are'} refused once you save:</div>
                {p.cutOff.map((c) => <div key={c.connection} data-testid="outbound-cut-off" data-connection={c.connection}><strong>{c.connection}</strong>{c.destination ? <> (<code>{c.destination}</code>)</> : null}</div>)}
                <div className="row" style={{ gap: 8, marginTop: 6 }}>
                  <button type="button" className="btn btn-sm" onClick={p.onCancel} data-testid="outbound-confirm-cancel">Keep editing</button>
                  <button type="button" className="btn btn-danger btn-sm" disabled={p.busy} onClick={p.onConfirm} data-testid="outbound-confirm">Save and cut them off</button>
                </div>
              </div>
            )}
            {p.canEdit ? (
              <div className="row" style={{ gap: 10, marginTop: 8 }}>
                <button type="button" className="btn btn-primary btn-sm" disabled={p.busy || problems.length > 0 || p.cutOff !== null} onClick={p.onSave} data-testid="outbound-save">{p.busy ? 'Saving…' : 'Save the list'}</button>
                {p.done && <span className="hint" data-testid="outbound-done">{p.done}</span>}
              </div>
            ) : (
              <div className="hint" style={{ marginTop: 6 }} data-testid="outbound-role">Changing the list needs the admin role on this server.</div>
            )}
          </>
        )}
      </div>
    </div>
  )
}

/**
 * The outbound list of a server's group: read for anyone who may read the server, changed by an administrator, kept in the group's state and used at once. A list that cuts off a connection of the
 * server is shown first and saved only once the administrator confirms. The server audits each change.
 */
export function OutboundList({ api, canEdit, server, queryKey }: { api: OutboundListApi; canEdit: boolean; server: string; queryKey: readonly unknown[] }) {
  const client = useQueryClient()
  const state = useQuery({ queryKey: [...queryKey, 'outbound'], queryFn: api.get, staleTime: 0 })
  const [form, setForm] = useState<{ restricted: boolean; text: string } | null>(null)
  const [done, setDone] = useState<string | null>(null)
  const [cutOff, setCutOff] = useState<OutboundConnectionProblem[] | null>(null)
  const save = useMutation({
    mutationFn: async ({ entries, confirm }: { entries: string[] | null; confirm: boolean }) => {
      if (!confirm && api.check) {
        const checked = await api.check(entries)
        if (checked.cut_off.length > 0) return { asked: checked.cut_off }
      }
      return { saved: await api.set(entries, confirm) }
    },
    onSuccess: (result) => {
      if ('asked' in result) { setCutOff(result.asked ?? []); return }
      const next = result.saved!
      client.setQueryData([...queryKey, 'outbound'], next)
      setForm(null)
      setCutOff(null)
      setDone(next.restricted ? `Saved: ${server} connects only to the listed destinations from now on.` : `Saved: ${server} connects anywhere from now on.`)
    },
  })
  const current = form ?? { restricted: state.data?.restricted ?? false, text: (state.data?.entries ?? []).join('\n') }
  const entries = current.restricted ? outboundEntries(current.text) : null
  return (
    <OutboundListView
      server={server} state={state.data ?? null} loading={state.isLoading} error={state.error ?? save.error} canEdit={canEdit}
      restricted={current.restricted} text={current.text} busy={save.isPending} done={done} cutOff={cutOff}
      onRestricted={(restricted) => { setForm({ ...current, restricted }); setDone(null); setCutOff(null); save.reset() }}
      onText={(text) => { setForm({ ...current, text }); setDone(null); setCutOff(null); save.reset() }}
      onSave={() => save.mutate({ entries, confirm: false })}
      onConfirm={() => save.mutate({ entries, confirm: true })}
      onCancel={() => setCutOff(null)}
    />
  )
}
