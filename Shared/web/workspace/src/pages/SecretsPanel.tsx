import { ErrorBanner } from '@dbdatakit/shell'
import { useDraft, useDraftOrNull } from '../draft'
import { stateWords, useProjectSecrets, type SecretRow } from '../projectSecrets'

/** The overview's lines, drawn without a query so a test can render them: each reference, where the draft names it, and per Runner and channel what names it there and whether the Runner holds it. */
export function SecretRowsView({ rows, onOpen }: { rows: SecretRow[]; onOpen?: (path: string) => void }) {
  if (rows.length === 0) return <div className="empty" data-testid="wsp-secrets-none">No file of this draft names a secret reference.</div>
  return (
    <ul style={{ listStyle: 'none', padding: 0, margin: '8px 0 0', display: 'flex', flexDirection: 'column', gap: 10 }}>
      {rows.map((r) => (
        <li key={r.reference} data-testid="wsp-secret" data-reference={r.reference} data-state={r.state}>
          <div className="row" style={{ gap: 8, alignItems: 'baseline' }}>
            <span className="mono">{r.reference}</span>
            <span className={r.state === 'missing' ? 'error' : 'hint'} data-testid="wsp-secret-state">{stateWords(r.state)}</span>
          </div>
          <div className="hint" data-testid="wsp-secret-places">
            Named in {r.places.map((p, i) => (
              <span key={`${p.file}:${p.line}`}>
                {i > 0 && ', '}
                {onOpen ? <button type="button" className="btn-link mono" onClick={() => onOpen(p.file)}>{p.file}:{p.line}</button> : <span className="mono">{p.file}:{p.line}</span>}
              </span>
            ))}
          </div>
          {r.bindings.map((b) => (
            <div key={`${b.runner}/${b.package}/${b.channel}`} className="hint" data-testid="wsp-secret-binding" data-runner={b.runner} data-channel={b.channel} data-state={b.state}>
              {b.runnerName}, {b.package} in {b.channel}: {b.usedBy.length > 0 ? `bound for ${b.usedBy.join(', ')}` : 'not bound there'}; {stateWords(b.state)}{b.problem ? ` (${b.problem})` : ''}
            </div>
          ))}
        </li>
      ))}
    </ul>
  )
}

/** The Secrets tab of a draft: every secret reference its files name, where the project's deploys bound it on a Runner and whether that Runner holds it. Nothing is written; no value is read. */
export function SecretsPanel({ onOpen }: { onOpen?: (path: string) => void }) {
  const draft = useDraft()
  const { rows, loading, error, hosted } = useProjectSecrets(draft)
  return (
    <div data-testid="wsp-secrets" data-loading={String(loading)}>
      <div className="hint">
        The references are read from this draft&apos;s files, the unsaved edits included. Whether a Runner holds a secret is read from the Runner through the console, as an administrator of it; the Workspace server holds no secret.
        {!hosted && ' These screens are not hosted by a console, so no Runner is asked.'}
      </div>
      <ErrorBanner error={error} />
      <SecretRowsView rows={rows} onOpen={onOpen} />
    </div>
  )
}

/** The choices of a `Secret` parameter: the draft's `secret:` references, with their state, as a list an input names; nothing outside a draft. */
export function SecretReferenceList({ listId }: { listId: string }) {
  const draft = useDraftOrNull()
  return draft ? <DraftSecretReferenceList listId={listId} /> : null
}

function DraftSecretReferenceList({ listId }: { listId: string }) {
  const { rows } = useProjectSecrets(useDraft())
  return (
    <datalist id={listId} data-testid={listId}>
      {rows.filter((r) => r.kind === 'secret').map((r) => <option key={r.reference} value={r.reference} label={stateWords(r.state)} />)}
    </datalist>
  )
}
