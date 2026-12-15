import { createContext, useCallback, useContext } from 'react'
import { useNavigate as useRouterNavigate, type NavigateOptions, type To } from 'react-router-dom'
import type { NavGroup } from './components/nav'

/** Where a product's app is mounted and which server it talks to (plan 13, U08). Standalone it is mounted at the root and talks to its own server. */
export interface ModuleInfo {
  /** The path the app's routes begin at, `''` at the root. Absolute links inside the app are written without it and given it here. */
  basePath: string
  /** What `/api/...` calls are sent to, `''` for the host's own. */
  apiBase: string
  /** A way back to the host the module is mounted in (the console's list of servers), shown first in the rail. Outside the module's base: the link is exactly as given. */
  home?: { to: string; title: string }
  /**
   * The host's own navigation, drawn on the module's screens instead of the module's alone: the module's entries are nested under the host's entry whose
   * `serverId` is this server, and the breadcrumb names the server. Its links are the host's addresses, not under the module's base.
   */
  host?: { nav: NavGroup[]; serverId: string; serverName: string }
}

export const ModuleContext = createContext<ModuleInfo>({ basePath: '', apiBase: '' })

export const useModule = () => useContext(ModuleContext)

/** The address `to` inside the module: an absolute one gets the module's base, a relative one is left as it is. */
export function prefixed(to: To, basePath: string): To {
  if (!basePath) return to
  if (typeof to === 'string') return to.startsWith('/') ? basePath + to : to
  return to.pathname?.startsWith('/') ? { ...to, pathname: basePath + to.pathname } : to
}

export function useNavigate() {
  const { basePath } = useModule()
  const navigate = useRouterNavigate()
  return useCallback(
    (to: To | number, options?: NavigateOptions) => (typeof to === 'number' ? navigate(to) : navigate(prefixed(to, basePath), options)),
    [navigate, basePath],
  ) as { (to: To, options?: NavigateOptions): void; (delta: number): void }
}

/** The location inside the module: the path without the module's base. */
export function usePathInModule(pathname: string): string {
  const { basePath } = useModule()
  return basePath && pathname.startsWith(basePath) ? pathname.slice(basePath.length) || '/' : pathname
}
