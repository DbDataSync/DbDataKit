import type { SignInElsewhere } from './types'

/** The identity home the console signs people in through, as it answers `GET /api/identity/home`. */
export interface ConsoleHome { server: string; issuer: string }

/** A client of the home, with the addresses it may send a signed-in person back to. */
export interface HomeClient { id: string; redirect_uris: string[] }

/** What is known of the callbacks a host's client at a home elsewhere needs: each with whether the home has it, or why that cannot be told (then none is known to be there). */
export type SignInAddresses =
  | { checked: true; rows: { name: string; url: string; registered: boolean }[]; missing: string[] }
  | { checked: false; rows: { name: string; url: string; registered: false }[]; reason: string }

/** An address compared as the home reads it: the host in lower case, no trailing slash. */
const sameAddress = (a: string, b: string) => {
  try { return new URL(a).href.replace(/\/+$/, '') === new URL(b).href.replace(/\/+$/, '') }
  catch { return a.replace(/\/+$/, '') === b.replace(/\/+$/, '') }
}

/** The console can read the home's clients only when the Gateway's home is the one the console signs people in through. */
export const isConsoleHome = (sign: SignInElsewhere, home: ConsoleHome | null) => home !== null && sameAddress(sign.home, home.issuer)

export function signInAddresses(sign: SignInElsewhere, home: ConsoleHome | null, clients: HomeClient[] | null, problem: string | null): SignInAddresses {
  const unchecked = (reason: string): SignInAddresses => ({ checked: false, rows: sign.callbacks.map((c) => ({ ...c, registered: false })), reason })
  if (!isConsoleHome(sign, home)) return unchecked(`This console signs people in through ${home === null ? 'no identity home' : home.issuer}, not through ${sign.home}, so it cannot read that home's clients.`)
  if (problem !== null) return unchecked(`The identity home's clients could not be read: ${problem}`)
  if (clients === null) return unchecked('Reading the identity home\'s clients…')
  const client = clients.find((c) => c.id === sign.client_id)
  if (!client) return unchecked(`The identity home has no client ${sign.client_id} (apps.home.clientId of this Gateway).`)
  const rows = sign.callbacks.map((c) => ({ ...c, registered: client.redirect_uris.includes(c.url) }))
  return { checked: true, rows, missing: rows.filter((r) => !r.registered).map((r) => r.url) }
}
