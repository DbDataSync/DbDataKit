import { ApiError, request } from '../api/http'
import { FailureDetail, type FailureDetailRecord } from './FailureDetail'
import { failureIdOf } from './failureText'

const readFailure = (id: string) => request<FailureDetailRecord>(`/api/v1/failures/${encodeURIComponent(id)}`)

/**
 * An error, in the words the service answered. When the service kept the failure's detail, the words end with its id, and an administrator of the service can read the detail under them (on a screen
 * of a managed server, through the console's relay).
 */
export function ErrorBanner({ error }: { error: unknown }) {
  if (!error) return null
  const message = error instanceof ApiError || error instanceof Error ? error.message : String(error)
  const failure = failureIdOf(error)

  return (
    <>
      <div className="banner error" role="alert" data-testid="error-banner">
        <span className="mark">!</span>
        <span>{message}</span>
      </div>
      {failure && <FailureDetail id={failure} load={readFailure} />}
    </>
  )
}
