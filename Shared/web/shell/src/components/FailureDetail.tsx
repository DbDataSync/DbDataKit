import { useState } from 'react'
import { ApiError } from '../api/http'
import { useIsAdmin } from './useIsAdmin'

/** One exception of a failure's chain, outermost first, as a service's `failure show` gives it. */
export interface FailureException {
  type: string
  message: string
  stack_trace?: string | null
}

/**
 * The detail a service keeps of a failure, read by its id (`GET /api/v1/failures/{id}`, the operation `failure show`): where it happened, the words everyone was told, the engine's own
 * message and code, and the chain of exceptions with their stacks. Only an administrator of the service reads it.
 * Design: docs/error-handling.md#who-reads-a-failures-detail
 */
export interface FailureDetailRecord {
  id: string
  at: string
  where: string
  words: string
  kind?: string | null
  code?: string | null
  engine_message?: string | null
  engine_code?: string | null
  exceptions: FailureException[]
}

export interface FailureDetailViewProps {
  id: string
  canRead: boolean
  detail: FailureDetailRecord | null
  error: unknown
  busy: boolean
  onShow: () => void
}

/**
 * The detail of one failure under its words: a button that reads it, for an administrator; for anyone else, the id to give one. A 404 says the service no longer keeps it (it keeps a
 * failure for a while, then lets it go).
 */
export function FailureDetailView({ id, canRead, detail, error, busy, onShow }: FailureDetailViewProps) {
  if (!canRead) return <div className="hint" data-testid="failure-detail-ask">An administrator of this service reads the detail of failure {id}.</div>
  if (!detail) {
    const gone = error instanceof ApiError && error.status === 404
    return (
      <div className="row" style={{ gap: 8 }}>
        <button type="button" className="btn" onClick={onShow} disabled={busy} data-testid="failure-detail-show">Show the detail</button>
        {gone && <span className="hint" data-testid="failure-detail-gone">The service no longer keeps failure {id}.</span>}
        {!!error && !gone && <span className="hint" data-testid="failure-detail-error">{error instanceof Error ? error.message : String(error)}</span>}
      </div>
    )
  }
  const rows: [string, string][] = [
    ['Failure', detail.id], ['When', detail.at], ['Where', detail.where], ['Kind', detail.kind ?? ''], ['Code', detail.code ?? ''],
    ['Engine message', detail.engine_message ?? ''], ['Engine code', detail.engine_code ?? ''],
  ]
  return (
    <div className="card" data-testid="failure-detail">
      <div className="card-body">
        {rows.filter(([, value]) => value !== '').map(([name, value]) => (
          <div key={name} className="row" style={{ gap: 12 }}>
            <span style={{ minWidth: 130 }} className="hint">{name}</span>
            <span className="mono" data-testid={`failure-detail-${name.toLowerCase().replace(/ /g, '-')}`}>{value}</span>
          </div>
        ))}
        {detail.exceptions.map((e, i) => (
          <details key={i} data-testid="failure-detail-exception">
            <summary className="mono">{e.type}: {e.message}</summary>
            {e.stack_trace && <pre className="mono" style={{ whiteSpace: 'pre-wrap' }}>{e.stack_trace}</pre>}
          </details>
        ))}
      </div>
    </div>
  )
}

/** {@link FailureDetailView} with its state: reads the detail through `load` when an administrator asks for it. */
export function FailureDetail({ id, load }: { id: string; load: (id: string) => Promise<FailureDetailRecord> }) {
  const canRead = useIsAdmin()
  const [detail, setDetail] = useState<FailureDetailRecord | null>(null)
  const [error, setError] = useState<unknown>(null)
  const [busy, setBusy] = useState(false)
  const onShow = () => {
    setBusy(true)
    setError(null)
    load(id).then(setDetail, setError).finally(() => setBusy(false))
  }
  return <FailureDetailView id={id} canRead={canRead} detail={detail} error={error} busy={busy} onShow={onShow} />
}
