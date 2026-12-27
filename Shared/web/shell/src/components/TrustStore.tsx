import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ErrorBanner } from './ErrorBanner'
import { policyText } from './trustPolicy'

/**
 * One publisher key the suite's signed policy names: its id, its public key, since when the signer signs with it, and whether the signer replaced it.
 * A replaced key keeps the versions it signed and signs no new one.
 */
export interface TrustKey {
  key_id: string
  public_key: string
  since: string
  retired: boolean
  retired_at: string | null
}

/** `GET /api/v1/trust/{kind}`: the keys the policy names, whether signed versions of the kind are required, and whether the group is marked `test`. */
export interface TrustState {
  kind: string
  required: boolean
  test_group: boolean
  keys: TrustKey[]
}

/**
 * The calls of a server's signature settings, for one kind. The keys come from the suite's policy and no call changes them. A server that keeps its own
 * on/off switch for signatures (the runner's `require_signatures`) leaves `setRequired` and `setGroupMode` out and the card shows the keys only.
 * Every write is an administrator's.
 */
export interface TrustApi {
  get: (kind: string) => Promise<TrustState>
  setRequired?: (kind: string, required: boolean) => Promise<unknown>
  setGroupMode?: (mode: 'test' | 'production') => Promise<unknown>
}

export interface TrustStoreViewProps {
  kind: string
  /** Null while it is not known. */
  state: TrustState | null
  loading: boolean
  error: unknown
  canEdit: boolean
  /** Whether the server has a signature requirement of its own per kind to switch (the shared API's); false leaves the switch out. */
  policyEditable: boolean
  busy: boolean
  onToggleRequired: () => void
}

/** The publisher keys of one kind without its calls: the policy's keys and the requirement switch. Hook-free so a test can draw it and press its buttons. */
export function TrustStoreView(p: TrustStoreViewProps) {
  const id = `trust-${p.kind}`
  return (
    <div className="card" data-testid="trust-store" data-kind={p.kind}>
      <div className="card-body">
        <div className="card-title">Publisher keys for {p.kind}</div>
        <ErrorBanner error={p.error} />
        {p.loading && <div className="empty" data-testid={`${id}-loading`}>Loading...</div>}
        {p.state && (
          <>
            <div data-testid={`${id}-required`} data-value={p.state.required}>Signatures: <strong>{p.state.required ? 'required' : 'optional'}</strong></div>
            <div className="hint" data-testid={`${id}-policy`}>{policyText(p.kind, p.state.required, p.state.test_group)}</div>
            {p.policyEditable && (
              <div className="row" style={{ gap: 12, margin: '8px 0' }}>
                <button type="button" className="btn btn-sm" disabled={!p.canEdit || p.busy} onClick={p.onToggleRequired} data-testid={`${id}-toggle`}>{p.state.required ? 'Make signatures optional' : 'Require signatures'}</button>
              </div>
            )}
            {p.state.keys.length === 0 && <div className="empty" data-testid={`${id}-none`}>The suite's policy names no publisher key here yet{p.state.required ? ', so every signed publish of it is refused until the console pushes a policy that names one' : ''}.</div>}
            {p.state.keys.length > 0 && (
              <table className="table" data-testid={`${id}-keys`}>
                <thead><tr><th>Key</th><th>Since</th><th>State</th></tr></thead>
                <tbody>
                  {p.state.keys.map((k) => (
                    <tr key={k.key_id} data-testid={`${id}-key`} data-key-id={k.key_id} data-retired={k.retired}>
                      <td><code title={k.public_key}>{k.key_id}</code></td>
                      <td>{k.since.slice(0, 10)}</td>
                      <td>{k.retired ? `replaced ${k.retired_at?.slice(0, 10) ?? ''}: versions it signed stay, new ones are refused` : 'signs new versions'}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
            <div className="hint" data-testid={`${id}-source`}>These are the keys the suite's signed policy names. The signer holds them; replacing one is <code>dbdatakit signer replace-keys</code> on the signer's machine.</div>
          </>
        )}
      </div>
    </div>
  )
}

/** The publisher keys of one kind: the ones the suite's policy names, and whether a signature is required. An administrator switches the requirement; everyone else reads. */
export function TrustStore({ kind, api, canEdit }: { kind: string; api: TrustApi; canEdit: boolean }) {
  const client = useQueryClient()
  const key = ['trust', kind]
  const state = useQuery({ queryKey: key, queryFn: () => api.get(kind), staleTime: 0 })
  const toggle = useMutation({ mutationFn: () => api.setRequired!(kind, !state.data!.required), onSuccess: () => client.invalidateQueries({ queryKey: key }) })
  return (
    <TrustStoreView
      kind={kind}
      state={state.data ?? null}
      loading={state.isLoading}
      error={state.error ?? toggle.error}
      canEdit={canEdit}
      policyEditable={api.setRequired !== undefined}
      busy={toggle.isPending}
      onToggleRequired={() => toggle.mutate()}
    />
  )
}
