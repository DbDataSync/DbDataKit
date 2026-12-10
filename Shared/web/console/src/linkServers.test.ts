import { describe, expect, it } from 'vitest'
import { isLinkable, linkDone, linkPurpose, linkableServers } from './linkServers'

const servers = [
  { id: 'r', name: 'Runner', product: 'dbdatakit-runner' },
  { id: 'g', name: 'Gateway', product: 'dbdatakit-gateway' },
  { id: 'w', name: 'Workspace', product: 'dbdatakit-workspace' },
  { id: 'b', name: 'Build', product: 'dbdatabuild' },
  { id: 'x', name: 'Unknown', product: null },
]

describe('linking a server to a gateway', () => {
  it('offers the Runner as the first end and nothing else (a paired Build or Sync server is not offered: they were deleted)', () => {
    expect(linkableServers(servers).map((i) => i.id)).toEqual(['r'])
    expect(isLinkable('dbdatakit-runner')).toBe(true)
    expect(isLinkable('dbdatasync')).toBe(false)
    expect(isLinkable('dbdatakit-gateway')).toBe(false)
    expect(isLinkable(null)).toBe(false)
  })

  it('says what the link lets the Runner do, and words the result', () => {
    expect(linkPurpose()).toContain('wrote a dataset')
    expect(linkDone('Runner one', 'Edge', 'edge')).toBe('Runner one now tells Edge (“edge”) when it writes data.')
  })
})
