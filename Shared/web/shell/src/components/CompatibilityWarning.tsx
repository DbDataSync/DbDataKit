import type { CompatibilityHold } from '../compatibility'

/**
 * The warning of a move the compatibility check held: each reader it breaks, what could not be checked, and the button that sends the move again confirmed. The Runner (and the console, for a Gateway's readers) keeps the confirmation in
 * its audit and in the note of the move.
 */
export function CompatibilityWarning({ held, busy, onConfirm }: { held: CompatibilityHold; busy: boolean; onConfirm: () => void }) {
  return (
    <div data-testid="compatibility-warning">
      {held.findings.length > 0 ? <p>This move breaks what other definitions read:</p> : held.saved.length > 0 ? <p>This move breaks what people saved:</p> : <p data-testid="compatibility-message">{held.message}</p>}
      <ul>{held.findings.map((f) => <li key={`${f.reader} ${f.table} ${f.column}`} data-testid="compatibility-finding">{f.text}</li>)}</ul>
      {held.saved.length > 0 && <ul>{held.saved.map((s) => <li key={s} data-testid="compatibility-saved">{s}</li>)}</ul>}
      {held.notChecked.length > 0 && <ul>{held.notChecked.map((n) => <li key={n} className="hint" data-testid="compatibility-not-checked">{n}</li>)}</ul>}
      <button type="button" className="btn btn-danger" disabled={busy} onClick={onConfirm} data-testid="compatibility-confirm">Go ahead anyway</button>
    </div>
  )
}
