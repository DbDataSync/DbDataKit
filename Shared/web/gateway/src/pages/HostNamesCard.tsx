import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useIsAdmin } from '@dbdatakit/shell'
import { gatewayApi } from '../api'
import { EMPTY_LIST, addName, changed, isWildcard, nameProblem, normalize, publicPort, removeName, setField, toBody, toggleMark } from '../hostNames'
import type { HostNameList, HostNamesAnswer } from '../types'

export interface HostNamesViewProps {
  loading: boolean
  loadError: string | null
  /** What the Gateway answered last (the saved list, its addresses and warnings). */
  saved: HostNamesAnswer | undefined
  /** The list being edited. */
  list: HostNameList
  /** The public port as typed. */
  portText: string
  allowed: boolean
  busy: boolean
  /** The Gateway's refusal of the last save, in its words. */
  refusal: string | null
  onList: (list: HostNameList) => void
  onPortText: (text: string) => void
  onSave: () => void
}

/**
 * The group's host-name list on the server settings screen: the names the public and Flight SQL listeners answer for, each with the secret that holds its certificate (none: the Gateway's), the sign-in host and the default app host,
 * and the port people reach the Gateway at. Stateless; the card holds the edit.
 */
export function HostNamesView(p: HostNamesViewProps) {
  const port = publicPort(p.portText)
  const problems = p.list.names.map((e, i) => nameProblem(e.name, p.list, i))
  const valid = problems.every((x) => x === null) && port !== undefined
  const dirty = p.saved ? changed(p.saved, { ...p.list, publicPort: port ?? null }) : p.list.names.length > 0
  const disabled = !p.allowed || p.busy
  return (
    <div className="card" style={{ marginTop: 16 }} data-testid="host-names">
      <div className="card-head"><span className="card-title">Host names</span></div>
      <div className="card-body">
        <p className="hint">
          The names this Gateway's group answers for on the public and Flight SQL listeners. A wildcard such as *.apps.example.com covers every name one label under it. A name without a certificate gets the Gateway's
          self-signed certificate for the list. The management listener keeps its own certificate, so a change here never changes what the console trusts.
        </p>
        {p.loading && <div className="empty">Reading the list…</div>}
        {p.loadError && <p role="alert" data-testid="host-names-load-error">{p.loadError}</p>}
        {!p.loading && !p.loadError && (
          <>
            {p.list.names.length === 0 && <div className="empty" data-testid="host-names-empty">No names yet: the Gateway answers every name with its own certificate, and its addresses use localhost.</div>}
            {p.list.names.map((e, i) => {
              const name = normalize(e.name)
              return (
                <div key={i} data-testid={`host-name-${i}`} style={{ marginBottom: 10 }}>
                  <div className="row" style={{ gap: 10, flexWrap: 'wrap', alignItems: 'center' }}>
                    <input className="input" aria-label="Name" placeholder="data.example.com" disabled={disabled} value={e.name} aria-invalid={problems[i] ? true : undefined}
                      onChange={(ev) => p.onList(setField(p.list, i, 'name', ev.target.value))} data-testid={`host-name-${i}-name`} />
                    <input className="input" aria-label="Certificate secret" placeholder="secret:… (none: the Gateway's)" disabled={disabled} value={e.certificate ?? ''}
                      onChange={(ev) => p.onList(setField(p.list, i, 'certificate', ev.target.value))} data-testid={`host-name-${i}-certificate`} />
                    <input className="input" aria-label="Certificate password secret" placeholder="password secret:… (optional)" disabled={disabled || !e.certificate} value={e.certificatePassword ?? ''}
                      onChange={(ev) => p.onList(setField(p.list, i, 'certificatePassword', ev.target.value))} data-testid={`host-name-${i}-password`} />
                    <label><input type="checkbox" disabled={disabled || isWildcard(name) || !name} checked={!!name && p.list.signInHost === name} onChange={() => p.onList(toggleMark(p.list, 'signInHost', i))} data-testid={`host-name-${i}-sign-in`} /> sign-in host</label>
                    <label><input type="checkbox" disabled={disabled || isWildcard(name) || !name} checked={!!name && p.list.defaultAppHost === name} onChange={() => p.onList(toggleMark(p.list, 'defaultAppHost', i))} data-testid={`host-name-${i}-default-app`} /> default app host</label>
                    <button type="button" className="btn" disabled={disabled} onClick={() => p.onList(removeName(p.list, i))} data-testid={`host-name-${i}-remove`}>Remove</button>
                  </div>
                  {problems[i] && <p className="hint" role="alert" data-testid={`host-name-${i}-problem`}>{problems[i]}</p>}
                  {(p.saved?.warnings ?? []).filter((w) => w.name === name).map((w, k) => <p key={k} className="hint" data-testid={`host-name-${i}-warning`}>{w.problem}</p>)}
                </div>
              )
            })}
            <div className="row" style={{ gap: 10, flexWrap: 'wrap', alignItems: 'center', marginBottom: 8 }}>
              <button type="button" className="btn" disabled={disabled} onClick={() => p.onList(addName(p.list))} data-testid="host-names-add">Add a name</button>
              <label htmlFor="host-names-port">Public port</label>
              <input id="host-names-port" className="input" style={{ width: 110 }} inputMode="numeric" placeholder="the listener's" disabled={disabled} value={p.portText} aria-invalid={port === undefined ? true : undefined}
                onChange={(ev) => p.onPortText(ev.target.value)} data-testid="host-names-port" />
              <span className="hint">The port people reach the Gateway at, when a balancer in front of it listens on another, such as 443.</span>
            </div>
            {port === undefined && <p className="hint" role="alert" data-testid="host-names-port-problem">A port number from 1 to 65535, or empty.</p>}
            {(p.saved?.warnings ?? []).filter((w) => w.name === null).map((w, k) => <p key={k} className="hint" data-testid="host-names-warning">{w.problem}</p>)}
            {p.saved?.signInUrl && <p className="hint" data-testid="host-names-sign-in-url">The identity home is at <span className="mono">{p.saved.signInUrl}</span>. Moving the sign-in host makes every person register their passkeys again.</p>}
            {p.saved?.appsUrl && <p className="hint" data-testid="host-names-apps-url">Links to apps point at <span className="mono">{p.saved.appsUrl}</span>.</p>}
            {p.refusal && <p role="alert" data-testid="host-names-refused">{p.refusal}</p>}
            <button type="button" className="btn btn-primary" disabled={disabled || !valid || !dirty} title={p.allowed ? undefined : 'The list is for administrators'} onClick={p.onSave} data-testid="host-names-save">Save the list</button>
            <p className="hint" style={{ marginTop: 8 }}>A change of a mark is used by the identity home and the apps host when the Gateway starts again.</p>
          </>
        )}
      </div>
    </div>
  )
}

/** The card: reads the list, holds the edit and saves it through the Gateway (an administrator's call, audited there). */
export function HostNamesCard() {
  const isAdmin = useIsAdmin()
  const queryClient = useQueryClient()
  const answer = useQuery({ queryKey: ['gateway', 'host-names'], queryFn: gatewayApi.hostNames.get, enabled: isAdmin, retry: false, refetchOnWindowFocus: false })
  const [draft, setDraft] = useState<HostNameList | null>(null)
  const [portDraft, setPortDraft] = useState<string | null>(null)
  const saved = answer.data
  const list = draft ?? saved ?? EMPTY_LIST
  const portText = portDraft ?? (saved?.publicPort != null ? String(saved.publicPort) : '')
  const save = useMutation({
    mutationFn: () => gatewayApi.hostNames.save(toBody({ ...list, publicPort: publicPort(portText) ?? null })),
    onSuccess: (next) => { queryClient.setQueryData(['gateway', 'host-names'], next); setDraft(null); setPortDraft(null) },
  })
  if (!isAdmin) return null
  return (
    <HostNamesView loading={answer.isPending} loadError={answer.error ? (answer.error instanceof Error ? answer.error.message : String(answer.error)) : null}
      saved={saved} list={list} portText={portText} allowed={isAdmin} busy={save.isPending}
      refusal={save.error ? (save.error instanceof Error ? save.error.message : String(save.error)) : null}
      onList={setDraft} onPortText={setPortDraft} onSave={() => save.mutate()} />
  )
}
