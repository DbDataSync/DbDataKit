import { expect, type Page, type Route } from '@playwright/test'
import { PRODUCT } from '../../../../Shared/web/shell/src/products'

// The Gateway's outbound list and its data sources against a Gateway whose relay is mocked in the page (the Gateway side, with the real list, the checks of the data sources, the refusals and the
// audit, is DbDataGateway.Tests' ManagementTests). The mock keeps the list and the data source files and refuses a write on a host the list does not hold, as the Gateway does; what the story shows
// is the screens.

const SERVER = 'gw-out'
const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })

export interface GatewayOutboundMock {
  sent: Record<string, any[]>
  lastBody: (key: string) => any
  entries: () => string[] | null
}

/** The address a data source file goes to: its stored address, else the host and port of its connection string (`Host=` or `Server=`). */
function destinationOf(text: string): string | null {
  const stored = /address:\s*\{\s*host:\s*([^,\s}]+),\s*port:\s*(\d+)/.exec(text)
  if (stored) return `${stored[1]}:${stored[2]}`
  const host = /(?:Host|Server)=(?:tcp:)?([^;,"']+)/i.exec(text)?.[1]
  if (!host) return null
  return `${host.toLowerCase()}:${/engine:\s*postgres/.test(text) ? 5432 : 1433}`
}

export async function mockGatewayOutbound(page: Page): Promise<GatewayOutboundMock> {
  let entries: string[] | null = ['tcp://sql01.internal:1433', 'tcp://pg01.internal:5432']
  const files: Record<string, { text: string; version: string }> = {
    erp: { text: 'schema: connection/2\nname: erp\nengine: sqlserver\naddress: { host: sql01.internal, port: 1433 }\nconnection_string: "Server=sql01.internal;Database=erp"\n', version: 'v1' },
    sales: { text: 'schema: connection/2\nname: sales\nengine: postgres\naddress: { host: pg01.internal, port: 5432 }\nconnection_string: "Host=pg01.internal;Database=sales"\n', version: 'v1' },
  }
  const sent: Record<string, any[]> = {}
  const listed = (destination: string) => entries === null || entries.includes(`tcp://${destination}`)
  const cutOff = (list: string[] | null) => Object.entries(files)
    .map(([name, f]) => ({ connection: name, destination: destinationOf(f.text) }))
    .filter((c) => list !== null && c.destination !== null && !list.includes(`tcp://${c.destination}`))
    .map((c) => ({ ...c, problem: `${c.destination} is not on the outbound list, so the connection is refused.` }))
  const state = () => ({ restricted: entries !== null, entries, additions: [{ reason: 'the console it joined', destination: 'console.internal:8790' }], connections: cutOff(entries) })

  await page.route('**/api/instances', (route) => route.request().method() === 'GET'
    ? json(route, [{ id: SERVER, name: 'Outbound gateway', url: 'https://gateway.invalid', product: PRODUCT.gateway, version: '1', apiVersion: 1, reachable: true, ready: true, problem: null, pairedAt: null }])
    : route.fallback())
  await page.route(`**/relay/${SERVER}/api/v1/**`, async (route) => {
    const request = route.request()
    const method = request.method()
    const tail = new URL(request.url()).pathname.slice(`/relay/${SERVER}/api/v1/`.length)
    const body = method === 'POST' || method === 'PUT' ? request.postDataJSON() as Record<string, any> : undefined
    if (method !== 'GET') (sent[`${method} ${tail}`] ??= []).push(body)
    if (tail === 'outbound' && method === 'GET') return json(route, state())
    if (tail === 'outbound/check') return json(route, { cut_off: cutOff(body!.entries) })
    if (tail === 'outbound' && method === 'PUT') {
      const cut = cutOff(body!.entries)
      if (cut.length > 0 && !body!.confirm) return json(route, { error: `The list would cut off ${cut.map((c) => c.connection).join(', ')}.`, cut_off: cut }, 409)
      entries = body!.entries
      return json(route, state())
    }
    if (tail === 'data-sources' && method === 'GET') return json(route, { data_sources: Object.keys(files).map((name) => ({ name, provider: 'sqlserver', status: 'ok' })) })
    const one = /^data-sources\/([^/]+)$/.exec(tail)?.[1]
    if (one && method === 'GET') return files[one] ? json(route, { name: one, text: files[one].text, version: files[one].version, grants: null, policy: null, secret_slots: [] }) : json(route, { error: 'There is no such data source.' }, 404)
    if (one && method === 'PUT') {
      const destination = destinationOf(body!.text)
      if (destination && !listed(destination))
        return json(route, { error: `${destination} is not on the outbound list, so the data source is refused. Add it to the Gateway's outbound list to save the data source.`, outbound: { destination, entry: `tcp://${destination}` } }, 409)
      const created = !files[one]
      const [host, port] = destination?.split(':') ?? []
      const text = host && !/address:/.test(body!.text) ? body!.text.replace(/^engine: .*$/m, (line: string) => `${line}\naddress: { host: ${host}, port: ${port} }`) : body!.text
      files[one] = { text, version: `v${Number((files[one]?.version ?? 'v0').slice(1)) + 1}` }
      return json(route, { created, version: files[one].version, diagnostics: [] })
    }
    return json(route, { error: 'There is no such call.' }, 404)
  })
  return { sent, lastBody: (key) => sent[key]?.at(-1), entries: () => entries }
}

/**
 * The Gateway's outbound list on its Settings screen: a list that cuts off a data source names it and is stored only when confirmed. Then a data source on a host off the list is refused naming it on
 * the data source screen, and the administrator adds the host to the list from there, after which the file is saved with the address its string names.
 */
export async function gatewayOutboundStory(page: Page) {
  const outside: string[] = []
  const origin = new URL(page.url()).origin
  page.on('request', (request) => { if (/^https?:/.test(request.url()) && !request.url().startsWith(origin)) outside.push(request.url()) })
  const gateway = await mockGatewayOutbound(page)
  const card = page.getByTestId('outbound-list')

  // ---- the list: both data sources are on it, and the console the Gateway joined is added by the service
  await page.goto(`/servers/${SERVER}/settings`)
  await expect(card.getByTestId('outbound-now')).toContainText('list has 2 destinations')
  await expect(card.getByTestId('outbound-addition')).toHaveAttribute('data-destination', 'console.internal:8790')
  await expect(card.getByTestId('outbound-connection')).toHaveCount(0)

  // ---- a list without the PostgreSQL server: the card names the data source it cuts off and stores nothing until the administrator confirms
  await card.getByTestId('outbound-entries').fill('tcp://sql01.internal:1433')
  await card.getByTestId('outbound-save').click()
  await expect(card.getByTestId('outbound-cut-off')).toHaveAttribute('data-connection', 'sales')
  expect(gateway.sent['PUT outbound']).toBeUndefined()
  await card.getByTestId('outbound-confirm').click()
  await expect(card.getByTestId('outbound-done')).toContainText('the Gateway connects only to the listed destinations from now on')
  expect(gateway.lastBody('PUT outbound')).toEqual({ entries: ['tcp://sql01.internal:1433'], confirm: true })
  await expect(card.getByTestId('outbound-connection')).toHaveAttribute('data-connection', 'sales')

  // ---- a new data source on a host off the list: refused naming it, and the administrator adds the host from the data source screen; the file is then saved with the address
  await page.goto(`/servers/${SERVER}/data-sources/stock?new=1`)
  await page.getByTestId('data-source-text').fill('schema: connection/2\nname: stock\nengine: sqlserver\nconnection_string: "Server=sql07.internal;Database=stock"\n')
  await page.getByTestId('data-source-save').click()
  await expect(page.getByTestId('data-source-outbound-offer')).toContainText('sql07.internal:1433 is not on the Gateway')
  await expect(page.getByTestId('data-source-outbound-offer')).toHaveAttribute('data-entry', 'tcp://sql07.internal:1433')
  await page.getByTestId('data-source-outbound-add').click()
  await expect(page).toHaveURL(new RegExp(`/servers/${SERVER}/data-sources/stock$`))
  // the list only grows, so the addition is sent confirmed: sales, cut off above, does not stop it
  expect(gateway.lastBody('PUT outbound')).toEqual({ entries: ['tcp://sql01.internal:1433', 'tcp://sql07.internal:1433'], confirm: true })
  expect(gateway.sent['PUT data-sources/stock']).toHaveLength(2)
  await expect(page.getByTestId('data-source-text')).toHaveValue(/address: \{ host: sql07\.internal, port: 1433 \}/)
  await expect(page.getByTestId('data-source-outbound-offer')).toHaveCount(0)
  expect(outside).toEqual([])
}
