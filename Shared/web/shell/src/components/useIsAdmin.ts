import { useAuthStatus } from '../api/hooks'
import { HOME_ROLE } from '../homeRoles'

/**
 * Whether the signed-in user may change anything.
 *
 * A Save button that always answers 403 is worse than no Save button — it invites somebody to do
 * work and then throws it away — so the affordances a viewer cannot use are not rendered.
 */
export function useIsAdmin() {
  const { data: status } = useAuthStatus()
  // Undefined while loading, and null for a person who holds no role here; the server refuses what they may not do,
  // so only a known viewer has the change buttons hidden.
  return status?.role !== HOME_ROLE.viewer
}
