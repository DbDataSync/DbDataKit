import { useState } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { shellApi } from '../api/shellApi'
import { useAuthStatus, useSignOut } from '../api/hooks'
import { ErrorBanner } from './ErrorBanner'
import { getCredential, isSupported } from './webauthn'
import { HOME_ROLE } from '../homeRoles'

/**
 * Whether anybody is signed in, and how to change that.
 *
 * The sign-in screen offers the methods this deployment offers, which the server says: a passkey, and the identity home once one is set up.
 */
export function SignInScreen({ product }: { product: string }) {
  const { data: status } = useAuthStatus()
  const queryClient = useQueryClient()
  const [passkeyError, setPasskeyError] = useState<unknown>(null)
  const [passkeyBusy, setPasskeyBusy] = useState(false)

  const signInWithPasskey = async () => {
    setPasskeyBusy(true)
    setPasskeyError(null)
    try {
      const options = await shellApi.auth.beginPasskey()
      const assertion = await getCredential(options)
      await shellApi.auth.completePasskey(assertion)
      await queryClient.invalidateQueries()
    } catch (ex) {
      setPasskeyError(ex)
    } finally {
      setPasskeyBusy(false)
    }
  }

  return (
    <div className="pane" data-testid="sign-in-screen">
      <div className="card" style={{ maxWidth: 460, margin: '10vh auto' }}>
        <div className="card-head"><span className="card-title">Sign in to {product}</span></div>
        <div className="card-body">
          <ErrorBanner error={passkeyError} />

          {isSupported() && status?.methods.includes('passkeys') && (
            <button
              type="button"
              className="btn"
              disabled={passkeyBusy}
              onClick={signInWithPasskey}
              data-testid="sign-in-passkey"
            >
              {passkeyBusy ? 'Waiting for your passkey…' : 'Sign in with a passkey'}
            </button>
          )}

          {status?.methods.includes('identity-home') && (
            // A full navigation, not a fetch: the identity home's sign-in is its own site, and the console's callback brings the person back here.
            <a
              className="btn btn-primary"
              href={`/api/identity/sign-in?returnUrl=${encodeURIComponent(window.location.pathname + window.location.search)}`}
              data-testid="sign-in-identity-home"
            >
              Sign in with the identity home
            </a>
          )}

          {status && status.methods.length === 0 && (
            <span className="hint">
              No sign-in method is configured on this deployment. Ask an administrator to configure
              Windows groups or turn Passkeys back on.
            </span>
          )}
        </div>
      </div>
    </div>
  )
}

/** Who is signed in, in the chrome. Absent entirely where the deployment does not authenticate —
 * a "signed in as nobody" badge would be noise on a single-user trusted-network install. */
export function SignedInAs() {
  const { data: status } = useAuthStatus()
  const signOut = useSignOut()

  if (!status?.authenticated || !status.displayName) return null

  return (
    <span className="row" style={{ gap: 8 }} data-testid="signed-in-as">
      <span style={{ font: '500 11.5px var(--ui)', color: 'var(--ink-4)' }}>
        {status.displayName}
        {status.role === HOME_ROLE.viewer && <span className="badge" style={{ marginLeft: 6 }}>VIEWER</span>}
      </span>
      <button
        type="button"
        className="btn btn-chrome"
        disabled={signOut.isPending}
        onClick={() => signOut.mutate()}
        data-testid="sign-out-button"
      >
        Sign out
      </button>
    </span>
  )
}
