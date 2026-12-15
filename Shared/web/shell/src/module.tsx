import { useEffect, type ReactNode } from 'react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import {
  Link as RouterLink,
  NavLink as RouterNavLink,
  Navigate as RouterNavigate,
  type LinkProps,
  type NavLinkProps,
  type NavigateProps,
} from 'react-router-dom'
import { currentApiBase, setApiBase } from './api/http'
import { ModuleContext, prefixed, useModule, type ModuleInfo } from './moduleContext'

// One cache per server: what one server answered is never shown as another's.
const caches = new Map<string, QueryClient>()
function cacheFor(key: string) {
  let client = caches.get(key)
  if (!client) {
    client = new QueryClient({ defaultOptions: { queries: { retry: 1, staleTime: 5000 } } })
    caches.set(key, client)
  }
  return client
}

/**
 * Mounts a product's app inside a host (plan 13, U08): its links keep working under `basePath`, its `/api` calls go to `apiBase`, and it has a cache of its own for this server.
 * The API base is set while rendering, before any child can ask for data, and put back when the module is left; only one module is on screen at a time.
 */
export function ModuleProvider({ info, children }: { info: ModuleInfo; children: ReactNode }) {
  setApiBase(info.apiBase)
  // Leaving the module gives the host its own API back: what the host asks for next is the host's, not this server's.
  useEffect(() => () => {
    if (currentApiBase() === info.apiBase.replace(/\/+$/, '')) setApiBase('')
  }, [info.apiBase])
  return (
    <ModuleContext.Provider value={info}>
      <QueryClientProvider client={cacheFor(info.apiBase)}>{children}</QueryClientProvider>
    </ModuleContext.Provider>
  )
}

/** The router's `Link`, for a module: an absolute `to` is inside the module. */
export function Link(props: LinkProps) {
  const { basePath } = useModule()
  return <RouterLink {...props} to={prefixed(props.to, basePath)} />
}

export function NavLink(props: NavLinkProps) {
  const { basePath } = useModule()
  return <RouterNavLink {...props} to={prefixed(props.to, basePath)} />
}

export function Navigate(props: NavigateProps) {
  const { basePath } = useModule()
  return <RouterNavigate {...props} to={prefixed(props.to, basePath)} />
}
