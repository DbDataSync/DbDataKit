/** The schemes an entry may have, with the port each defaults to (tcp has none). */
const PORTS: Record<string, number | undefined> = { http: 80, https: 443, ssh: 22, git: 9418, tcp: undefined }

/**
 * What is wrong with one entry, in words, or null when the server would take it: `scheme://host[:port]` with the scheme http, https, ssh, git or tcp (which needs a port), a host that is a name, an address
 * or `*.suffix`, and no path, query or login. The server checks again and names the entry when it refuses one.
 */
export function outboundEntryProblem(entry: string): string | null {
  const text = entry.trim()
  const sep = text.indexOf('://')
  if (sep <= 0) return `${text} has no scheme: write https://host, ssh://host or tcp://host:port.`
  const scheme = text.slice(0, sep).toLowerCase()
  if (!(scheme in PORTS)) return `${text} has the scheme ${scheme}, which is none of http, https, ssh, git, tcp.`
  const rest = text.slice(sep + 3)
  if (rest.length === 0 || /[/?#@\s]/.test(rest)) return `${text} holds more than a host and a port (no path, query, login or space).`
  let host = rest
  let port: string | null = null
  if (rest.startsWith('[')) {
    const close = rest.indexOf(']')
    if (close < 0) return `${text} has an IPv6 address with no closing bracket.`
    host = rest.slice(1, close)
    if (close + 1 < rest.length) {
      if (rest[close + 1] !== ':') return `${text} has text after the address.`
      port = rest.slice(close + 2)
    }
  } else {
    const colon = rest.lastIndexOf(':')
    if (colon >= 0) { host = rest.slice(0, colon); port = rest.slice(colon + 1) }
  }
  const wildcard = host.startsWith('*.')
  const name = wildcard ? host.slice(2) : host
  if (name.length === 0 || name.includes('*') || name.includes('..') || (wildcard && !name.includes('.'))) return `${text} has ${wildcard ? 'a wildcard that is not *.name.suffix' : 'no host'}.`
  if (port === null) return PORTS[scheme] === undefined ? `${text} needs a port: tcp has no default.` : null
  const n = /^\d+$/.test(port) ? Number(port) : NaN
  return n >= 1 && n <= 65535 ? null : `${text} has a port that is not a number from 1 to 65535.`
}

/** The entries of the text box: one a line, blank lines and spaces left out. */
export function outboundEntries(text: string): string[] {
  return text.split(/\r?\n/).map((l) => l.trim()).filter((l) => l.length > 0)
}
