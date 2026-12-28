import type { JoinChoices, JoinProduct, JoinTokenRequest } from './api'

/** The Add a server form as the person fills it in: every field as typed. */
export interface InviteForm {
  product: string
  roles: string[]
  group: string
  minutes: string
  /** The console's address as the server's machine reaches it. */
  url: string
  /** For a machine's token: the services it may join. */
  services: string[]
  /** For a machine's token: the group typed for a Gateway or a Runner, by service. */
  serviceGroups: Record<string, string>
  /** For a machine's token: the machine it joins, as the console calls its services. */
  machine: string
}

/** The form as it opens: nothing chosen, the console's default ceiling and lifetime (as `setup invite` makes a token), no group, the address this browser reached the console at. */
export function emptyInviteForm(origin: string, choices: JoinChoices): InviteForm {
  return { product: '', roles: [...choices.defaultRoles], group: '', minutes: String(choices.defaultMinutes), url: origin, services: [], serviceGroups: {}, machine: '' }
}

/** Whether the form makes a machine's token (`dbdatakit join`) rather than a single server's. */
export function isMachine(form: InviteForm, choices: JoinChoices): boolean {
  return form.product === choices.machine.id
}

/** Every product the form offers, the machine's services first, for the names a token is shown by. */
export function allProducts(choices: JoinChoices): JoinProduct[] {
  // the machine's command is the host service's program, `dbdatakit join` (retired-name-ok)
  return [{ id: choices.machine.id, label: choices.machine.label, noun: choices.machine.noun, program: 'dbdatakit' }, ...choices.products]
}

const groupPattern = /^[A-Za-z0-9._-]{1,64}$/

/** What is wrong with the form, field by field, in the words shown beside it; empty when the token can be made. */
export function inviteProblems(form: InviteForm, choices: JoinChoices): Partial<Record<keyof InviteForm, string>> {
  const problems: Partial<Record<keyof InviteForm, string>> = {}
  if (!allProducts(choices).some((p) => p.id === form.product)) problems.product = 'Choose the server that joins.'
  if (form.roles.length === 0) problems.roles = 'Choose at least one role.'
  if (isMachine(form, choices)) {
    // whether the name is a DNS name or an address is the console's check, which says so in its answer
    if (!form.machine.trim()) problems.machine = 'Name the machine: the name or address the console calls its services at.'
    if (form.services.some((s) => (form.serviceGroups[s] ?? '').trim() && !groupPattern.test((form.serviceGroups[s] ?? '').trim()))) problems.serviceGroups = 'A group is letters, digits and . _ -, up to 64.'
  } else {
    const group = form.group.trim()
    if (group && !groupPattern.test(group)) problems.group = 'A group is letters, digits and . _ -, up to 64.'
  }
  const minutes = form.minutes.trim()
  if (!/^\d+$/.test(minutes) || Number(minutes) < 1 || Number(minutes) > choices.maxMinutes) problems.minutes = `A whole number of minutes from 1 to ${choices.maxMinutes}.`
  if (!isConsoleAddress(form.url)) problems.url = 'An https address with a host and a port, such as https://console.example.com:7800.'
  return problems
}

/** Whether the text is an address a server can be told to join at: https, a host and a port at most, nothing after it. */
export function isConsoleAddress(text: string): boolean {
  let url: URL
  try { url = new URL(text.trim()) } catch { return false }
  return url.protocol === 'https:' && url.hostname !== '' && (url.pathname === '/' || url.pathname === '') && !url.search && !url.hash && !url.username && !url.password
}

/** The body of the request that makes the token: the roles in the order the form lists them, an empty group as none. */
export function inviteRequest(form: InviteForm, choices: JoinChoices): JoinTokenRequest {
  const request: JoinTokenRequest = {
    product: form.product,
    roles: choices.roles.filter((r) => form.roles.includes(r)),
    group: isMachine(form, choices) ? null : form.group.trim() || null,
    minutes: Number(form.minutes.trim()),
    url: form.url.trim().replace(/\/+$/, ''),
  }
  if (isMachine(form, choices)) {
    request.machine = form.machine.trim()
    // in the order the console lists them, a group after a colon where one was typed
    request.services = choices.machine.services.filter((s) => form.services.includes(s)).map((s) => {
      const group = choices.machine.groupServices.includes(s) ? (form.serviceGroups[s] ?? '').trim() : ''
      return group ? `${s}:${group}` : s
    })
  }
  return request
}

/** The services with one turned on or off. */
export function toggleService(services: string[], service: string, on: boolean): string[] {
  return on ? (services.includes(service) ? services : [...services, service]) : services.filter((s) => s !== service)
}

/** The roles with one turned on or off. */
export function toggleRole(roles: string[], role: string, on: boolean): string[] {
  return on ? (roles.includes(role) ? roles : [...roles, role]) : roles.filter((r) => r !== role)
}

/** The name a person reads for a product id (`runner` is "Runner"); the id itself for one the console does not list. */
export function productLabel(products: JoinProduct[], id: string): string {
  return products.find((p) => p.id === id)?.label ?? id
}

/** The name a sentence uses for a product id (`proxy-x32` is "32-bit ODBC proxy"); the id itself for one the console does not list. */
export function productNoun(products: JoinProduct[], id: string): string {
  return products.find((p) => p.id === id)?.noun ?? id
}

/** "in 14 min", "in 3 h", or "ended": how long a token still works. */
export function endsIn(iso: string, now: number): string {
  const seconds = Math.round((Date.parse(iso) - now) / 1000)
  if (Number.isNaN(seconds)) return 'unknown'
  if (seconds <= 0) return 'ended'
  if (seconds < 90) return `in ${seconds} s`
  const minutes = Math.round(seconds / 60)
  return minutes < 90 ? `in ${minutes} min` : `in ${Math.round(minutes / 60)} h`
}
