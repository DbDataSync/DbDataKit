// The one place the apps' calls leave from: same-origin, JSON, errors as ApiError.

export class ApiError extends Error {
  status: number
  /** What the server sent with the refusal, when it was JSON: a refused write carries the diagnostics that say why. */
  body: unknown

  constructor(status: number, message: string, body?: unknown) {
    super(message)
    this.name = 'ApiError'
    this.status = status
    this.body = body
  }
}

let apiBase = ''

/**
 * Where this app's `/api/...` calls and `/hubs/...` connections go. A product's own app calls its own server (`''`); a module hosted by the console calls the server it manages through the console's relay
 * (`/relay/<server>`). The sign-in and notification calls, the host's list of servers, its promotions (plan 30 PB06, a package moved between two servers by the console) and its deploys (a build of a Workspace server sent to a Runner or
 * a Gateway by the console) always go to the host the app is served by, whatever the base: who is signed in is the console's answer, not a managed server's.
 * So does a Workspace screen's read of a database's shape (`/api/workspace-catalog/...`): the console starts it on a Runner, and the Workspace server is never asked to.
 * And a development login a Workspace screen sends (`/api/workspace-dev-logins/...`): the console puts it on a Runner, and the Workspace server never receives it.
 * And which identity home the console signs people in through (`/api/identity/home`): the console's answer too.
 * And the install's channels list (`/api/channels`): the console holds it, and every server's screens read the same answer.
 */
export function setApiBase(base: string) {
  apiBase = base.replace(/\/+$/, '')
}

/** The base now in effect; a module being left puts back the base it found, but only if nobody has set another since. */
export function currentApiBase() {
  return apiBase
}

const HOST_OWN = ['/api/auth', '/api/notifications', '/api/instances', '/api/promotions', '/api/deploys', '/api/workspace-catalog', '/api/workspace-dev-logins', '/api/channels', '/api/identity/home']

export function apiUrl(path: string): string {
  if (!apiBase || !(path.startsWith('/api/') || path.startsWith('/hubs/')) || HOST_OWN.some((own) => path === own || path.startsWith(own + '/') || path.startsWith(own + '?'))) return path
  return apiBase + path
}

export async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(apiUrl(path), {
    ...init,
    // The session is a cookie, and a cross-origin dev setup (Vite on 5173 proxying to the API) does
    // not send one unless asked. Without this, signing in appears to do nothing.
    credentials: 'same-origin',
    headers: { 'Content-Type': 'application/json', ...init?.headers },
  })

  if (!response.ok) {
    let message = response.statusText
    let parsed: unknown
    try {
      const body = await response.json()
      parsed = body
      message = body.error ?? body.title ?? message
    } catch {
      // No JSON body — fall back to the status text already captured.
    }
    throw new ApiError(response.status, message, parsed)
  }

  if (response.status === 204) return undefined as T
  const text = await response.text()
  return text ? (JSON.parse(text) as T) : (undefined as T)
}

export const put = <T>(path: string, body: unknown) =>
  request<T>(path, { method: 'PUT', body: JSON.stringify(body) })
