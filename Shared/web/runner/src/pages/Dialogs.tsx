import { useEffect } from 'react'
import { useMutation } from '@tanstack/react-query'
import { ErrorBanner } from '@dbdatakit/shell'
import { compatibilityHold, type CompatibilityHold } from '../compatibility'

export function Modal({ label, testId, onCancel, children }: { label: string; testId: string; onCancel: () => void; children: React.ReactNode }) {
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') onCancel() }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [onCancel])
  return (
    <div className="modal-backdrop" onMouseDown={(e) => { if (e.target === e.currentTarget) onCancel() }}>
      <div className="modal" role="dialog" aria-modal="true" aria-label={label} data-testid={testId}>
        <div className="card-head"><span className="card-title">{label}</span></div>
        <div className="card-body">{children}</div>
      </div>
    </div>
  )
}

export function ConfirmDialog({ label, text, go, onCancel, onDone }: { label: string; text: string; go: (confirmCompatibility: boolean) => Promise<unknown>; onCancel: () => void; onDone: (answer: unknown) => void }) {
  const run = useMutation({ mutationFn: (confirmCompatibility: boolean) => go(confirmCompatibility), onSuccess: onDone })
  const held = compatibilityHold(run.error)
  return (
    <Modal label={label} testId="runner-confirm-dialog" onCancel={onCancel}>
      <p>{text}</p>
      {held ? <CompatibilityWarning held={held} busy={run.isPending} onConfirm={() => run.mutate(true)} /> : <ErrorBanner error={run.error} />}
      <div className="row" style={{ gap: 8, justifyContent: 'flex-end' }}>
        <button type="button" className="btn" onClick={onCancel} data-testid="runner-confirm-cancel">Cancel</button>
        <button type="button" className="btn btn-danger" disabled={run.isPending} onClick={() => run.mutate(false)} data-testid="runner-confirm-go">{label}</button>
      </div>
    </Modal>
  )
}

/**
 * The warning of a move the compatibility check held: each reader it breaks, what could not be checked, and the button that sends the move again confirmed. The Runner (and the console, for a Gateway's readers) keeps the confirmation in
 * its audit and in the note of the move.
 */
export function CompatibilityWarning({ held, busy, onConfirm }: { held: CompatibilityHold; busy: boolean; onConfirm: () => void }) {
  return (
    <div data-testid="runner-compatibility-warning">
      <p>This move breaks what other definitions read:</p>
      <ul>{held.findings.map((f) => <li key={`${f.reader} ${f.table} ${f.column}`} data-testid="runner-compatibility-finding">{f.text}</li>)}</ul>
      {held.notChecked.length > 0 && <ul>{held.notChecked.map((n) => <li key={n} className="hint" data-testid="runner-compatibility-not-checked">{n}</li>)}</ul>}
      <button type="button" className="btn btn-danger" disabled={busy} onClick={onConfirm} data-testid="runner-compatibility-confirm">Go ahead anyway</button>
    </div>
  )
}
