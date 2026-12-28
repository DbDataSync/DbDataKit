import { describe, expect, it } from 'vitest'
import { isLinkable, linkDone, linkPurpose, linkableServers, unlinkDone } from './linkServers'
import { PRODUCT } from '@dbdatakit/shell'

const servers = [
  { id: 'r', name: 'Runner', product: PRODUCT.runner },
  { id: 'g', name: 'Gateway', product: PRODUCT.gateway },
  { id: 'w', name: 'Workspace', product: PRODUCT.workspace },
  { id: 'b', name: 'Build', product: 'dbdatabuild' },
  { id: 'x', name: 'Unknown', product: null },
]

describe('linking a server to a gateway', () => {
  it('offers the Runner as the first end and nothing else (a paired Build or Sync server is not offered: they were deleted)', () => {
    expect(linkableServers(servers).map((i) => i.id)).toEqual(['r'])
    expect(isLinkable(PRODUCT.runner)).toBe(true)
    expect(isLinkable('dbdatasync')).toBe(false)
    expect(isLinkable(PRODUCT.gateway)).toBe(false)
    expect(isLinkable(null)).toBe(false)
  })

  it('says what the link lets each group do, and words the result', () => {
    expect(linkPurpose()).toContain('wrote a dataset')
    expect(linkPurpose()).toContain('run a task')
    const rules = ['{ caller: runner/main, call: gateway/edge, areas: [data, lineage] }', '{ caller: gateway/edge, call: runner/main, areas: [runs] }']
    expect(linkDone('Runner one', 'Edge', rules, null))
      .toBe('Runner one and Edge are linked; the trust policy has the rules { caller: runner/main, call: gateway/edge, areas: [data, lineage] } and { caller: gateway/edge, call: runner/main, areas: [runs] }.')
    expect(linkDone('Runner one', 'Edge', [], null)).toBe('Runner one and Edge are linked; the trust policy already let them.')
    expect(linkDone('Runner one', 'Edge', [], 'eu')).toBe('Runner one and Edge are linked; the trust policy already let them. Edge was linked with Runner group eu; that link is removed.')
    expect(unlinkDone('Runner one', 'Edge', rules.slice(0, 1))).toBe('Runner one and Edge are no longer linked; the trust policy no longer has { caller: runner/main, call: gateway/edge, areas: [data, lineage] }.')
  })
})
