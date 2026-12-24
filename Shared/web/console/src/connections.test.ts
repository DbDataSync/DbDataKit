import { afterEach, describe, expect, it, vi } from 'vitest'
import { PRODUCT } from '@dbdatakit/shell'
import { keepsConnections, loadConnections, gatewayConnectionRow, sortConnections } from './connections'
import type { InstanceSummary } from './api'

const server = (id: string, name: string, product: string, reachable = true): InstanceSummary => ({ id, name, url: 'https://x', product, version: '1', apiVersion: 1, reachable, ready: true, problem: null, joinedAt: null })
const second = server('p2', 'Gateway core', PRODUCT.gateway)
const gateway = server('p1', 'Gateway edge', PRODUCT.gateway)
const build = server('b1', 'Build', 'dbdatabuild')

afterEach(() => vi.unstubAllGlobals())

const answers = (routes: Record<string, () => Response>) =>
  vi.stubGlobal('fetch', vi.fn(async (url: string) => {
    const route = routes[url]
    if (!route) throw new Error(`unexpected call ${url}`)
    return route()
  }))
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

describe('the connections view', () => {
  it('describes a Gateway data source by what it may do and who manages it', () => {
    expect(gatewayConnectionRow(gateway, { name: 'erp', engine: 'sqlserver', access: 'readonly', valid: true, managed_by: null })).toMatchObject({ detail: 'readonly, by hand', product: PRODUCT.gateway })
    expect(gatewayConnectionRow(gateway, { name: 'wh', engine: 'sqlserver', access: 'readwrite', valid: true, managed_by: 'build-1' }).detail).toBe('readwrite, managed by build-1')
    expect(gatewayConnectionRow(gateway, { name: 'bad', engine: null, access: null, valid: false, managed_by: null })).toMatchObject({ valid: false, detail: 'the file is not valid' })
  })

  it('lists the connections of every server that keeps them, by server and name, and skips servers that keep none or do not answer', async () => {
    answers({
      '/relay/p2/api/v1/data-sources': () => json({ data_sources: [{ name: 'zeta', engine: 'postgres', access: 'readonly', valid: true, managed_by: null }, { name: 'alpha', engine: 'sqlserver', access: 'readonly', valid: true, managed_by: null }] }),
      '/relay/p1/api/v1/data-sources': () => json({ data_sources: [{ name: 'erp', engine: 'sqlserver', access: 'readonly', valid: true, managed_by: null }] }),
    })

    const { rows, problems } = await loadConnections([second, gateway, build, server('s1', 'Sync', 'dbdatasync'), server('x', 'Down', PRODUCT.gateway, false)])

    expect(problems).toEqual([])
    expect(rows.map((r) => `${r.serverName}/${r.name}`)).toEqual(['Gateway core/alpha', 'Gateway core/zeta', 'Gateway edge/erp'])
  })

  it('names a server whose list is refused, with its words, and still shows the others', async () => {
    answers({
      '/relay/p2/api/v1/data-sources': () => json({ error: 'the list could not be read' }, 400),
      '/relay/p1/api/v1/data-sources': () => json({ data_sources: [{ name: 'erp', engine: 'sqlserver', access: 'readonly', valid: true, managed_by: null }] }),
    })

    const { rows, problems } = await loadConnections([second, gateway])

    expect(rows.map((r) => r.name)).toEqual(['erp'])
    expect(problems).toEqual([{ server: 'Gateway core', message: 'the list could not be read' }])
  })

  it('keeps connections on Gateways that answer, and nowhere else', () => {
    expect([second, gateway, build, server('s1', 'Sync', 'dbdatasync'), server('x', 'Down', PRODUCT.gateway, false)].map(keepsConnections)).toEqual([true, true, false, false, false])
    const ds = (name: string) => gatewayConnectionRow(gateway, { name, engine: 'x', access: null, valid: true, managed_by: null })
    expect(sortConnections([ds('b'), ds('a')]).map((r) => r.name)).toEqual(['a', 'b'])
  })
})
