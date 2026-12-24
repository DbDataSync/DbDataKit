// The lists the connection form picks from (Design: docs/integrations.md#the-form-of-a-connection), read from the servers the console manages: the Kerberos
// accounts each Runner and Gateway holds, the joined ODBC proxies and the sources each publishes. A server that does not answer leaves out its part; the form
// then offers what it has, or a typed field when a list is empty.
import { PRODUCT, kerberosAccountsApi } from '@dbdatakit/shell'
import type { InstanceSummary } from './api'
import { isOdbcProxy, proxyApi } from './odbcProxy'
import type { PickLists } from './connectionForms'

/** How the lists are read: per server, through the console's relay. Tests give their own. */
export interface PickSources {
  kerberosAccounts: (server: string) => Promise<{ name: string }[]>
  sources: (server: string) => Promise<{ sources: { name: string }[] }>
}

export const relayPickSources: PickSources = {
  kerberosAccounts: (server) => kerberosAccountsApi(`/relay/${encodeURIComponent(server)}/api/v1/kerberos/accounts`).list(),
  sources: (server) => proxyApi.sources(server),
}

/** The servers a database connection can be tested on: the Runners, by name. */
export const testServers = (instances: InstanceSummary[]): InstanceSummary[] => instances.filter((i) => i.product === PRODUCT.runner)

const unique = (names: string[]): string[] => [...new Set(names)].sort((a, b) => a.localeCompare(b))

/** The accounts of every Runner and Gateway (each name once), the joined proxies by name and each proxy's sources. A server that fails to answer is left out. */
export async function loadPicks(instances: InstanceSummary[], from: PickSources = relayPickSources): Promise<PickLists> {
  const signers = instances.filter((i) => i.product === PRODUCT.runner || i.product === PRODUCT.gateway)
  const proxies = instances.filter((i) => isOdbcProxy(i.product))
  const accounts = await Promise.all(signers.map((i) => from.kerberosAccounts(i.id).then((a) => a.map((x) => x.name), () => [] as string[])))
  const sources = await Promise.all(proxies.map((i) => from.sources(i.id).then((r) => r.sources.map((x) => x.name), () => [] as string[])))
  return {
    kerberosAccounts: unique(accounts.flat()),
    proxies: unique(proxies.map((p) => p.name)),
    sources: Object.fromEntries(proxies.map((p, n) => [p.name, unique(sources[n])])),
  }
}
