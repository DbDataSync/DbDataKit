import type { HostNameEntry, HostNameList } from './types'

/** A list with nothing on it: what a group that has not set one has. */
export const EMPTY_LIST: HostNameList = { names: [], signInHost: null, defaultAppHost: null, publicPort: null }

/** A name as the Gateway compares it: trimmed, lower case, without a trailing dot. */
export const normalize = (name: string) => name.trim().replace(/\.$/, '').toLowerCase()

export const isWildcard = (name: string) => name.startsWith('*.')

/** What is wrong with a name typed into the list, in the Gateway's words, or null. The Gateway checks again when the list is saved. */
export function nameProblem(raw: string, list: HostNameList, index: number): string | null {
  const name = normalize(raw)
  if (!name) return 'Type a name, such as data.example.com or *.apps.example.com.'
  if (/^\d+\.\d+\.\d+\.\d+$/.test(name) || name.includes(':')) return `${name} is an IP address; the list holds DNS names.`
  const dns = isWildcard(name) ? name.slice(2) : name
  if (dns.includes('*')) return `${name} has a * that is not its whole first label; a wildcard is written *.apps.example.com.`
  if (isWildcard(name) && !dns.includes('.')) return `${name} covers every name under a top-level domain; a wildcard needs at least two labels after *.`
  if (!dns.split('.').every((l) => /^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$/.test(l))) return `${name} is not a DNS name: each label is letters, digits and hyphens.`
  if (list.names.some((e, i) => i !== index && normalize(e.name) === name)) return `${name} is on the list twice.`
  return null
}

/** The list with one more, empty, entry at the end. */
export const addName = (list: HostNameList): HostNameList => ({ ...list, names: [...list.names, { name: '' }] })

/** The list without entry `index`; a mark on that name goes with it. */
export function removeName(list: HostNameList, index: number): HostNameList {
  const gone = normalize(list.names[index]?.name ?? '')
  return {
    ...list,
    names: list.names.filter((_, i) => i !== index),
    signInHost: list.signInHost === gone ? null : list.signInHost,
    defaultAppHost: list.defaultAppHost === gone ? null : list.defaultAppHost,
  }
}

/** The list with one field of entry `index` changed; renaming a marked name moves its mark with it. An empty certificate field means none. */
export function setField(list: HostNameList, index: number, field: keyof HostNameEntry, value: string): HostNameList {
  const before = normalize(list.names[index]?.name ?? '')
  const names = list.names.map((e, i) => (i === index ? { ...e, [field]: field === 'name' ? value : (value.trim() || null) } : e))
  if (field !== 'name') return { ...list, names }
  const after = normalize(value)
  return {
    ...list,
    names,
    signInHost: list.signInHost && list.signInHost === before ? after : list.signInHost,
    defaultAppHost: list.defaultAppHost && list.defaultAppHost === before ? after : list.defaultAppHost,
  }
}

/** The list with a mark on the name of entry `index`, or off it when it is there already. A wildcard is never marked. */
export function toggleMark(list: HostNameList, mark: 'signInHost' | 'defaultAppHost', index: number): HostNameList {
  const name = normalize(list.names[index]?.name ?? '')
  if (!name || isWildcard(name)) return list
  return { ...list, [mark]: list[mark] === name ? null : name }
}

/** The public port as typed: empty is none; a whole number from 1 to 65535, else undefined (not valid yet). */
export function publicPort(text: string): number | null | undefined {
  if (!text.trim()) return null
  const n = Number(text.trim())
  return Number.isInteger(n) && n >= 1 && n <= 65535 ? n : undefined
}

/** What is sent with PUT: names normalized, empty certificate fields left out. */
export function toBody(list: HostNameList): HostNameList {
  return {
    names: list.names.map((e) => ({ name: normalize(e.name), ...(e.certificate ? { certificate: e.certificate.trim() } : {}), ...(e.certificatePassword ? { certificatePassword: e.certificatePassword.trim() } : {}) })),
    signInHost: list.signInHost,
    defaultAppHost: list.defaultAppHost,
    publicPort: list.publicPort,
  }
}

/** Whether the edited list differs from the saved one. */
export const changed = (saved: HostNameList, edited: HostNameList) => JSON.stringify(toBody(saved)) !== JSON.stringify(toBody(edited))
