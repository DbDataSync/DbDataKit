import { describe, expect, it } from 'vitest'
import type { Overview } from '../types'
import { listeners, versionNote } from './OverviewPage'
import { PRODUCT } from '@dbdatakit/shell'

const overview: Overview = {
  product: typeof PRODUCT.gateway, version: '1.2.0', instance_id: 'gw1', started: '2026-12-04T08:00:00Z', uptime_seconds: 120,
  flightsql: { listen: ['https://0.0.0.0:7821', 'https://[::]:7821'] },
  data_sources: 1, users: 0, windows_accounts: 0, pass_through: false, jwt: true, sessions: 0, running_queries: 0,
  waiting_for_a_slot: 0, refused_for_want_of_a_slot_total: 0, locked_out_clients: 0, failures_last_hour: 0,
}

describe('the overview', () => {
  it('names every address Flight SQL listens on, read from the nested flightsql.listen', () => {
    expect(versionNote(overview)).toBe('Version 1.2.0, up 2 min, serving Flight SQL on https://0.0.0.0:7821, https://[::]:7821.')
  })

  it('lists every listener with its addresses, and the host names with their marks on the public one', () => {
    const rows = listeners({
      ...overview,
      public: { listen: ['https://0.0.0.0:7820'], hostNames: { names: [{ name: 'data.example.com' }, { name: '*.apps.example.com' }], signInHost: 'data.example.com', defaultAppHost: 'data.example.com', publicPort: 443 } },
      management: { listen: ['https://127.0.0.1:7822'] },
      store: { listen: ['https://0.0.0.0:7830'] },
    })
    expect(rows.map((r) => r.key)).toEqual(['public', 'flightsql', 'management', 'store'])
    expect(rows[0].listen).toEqual(['https://0.0.0.0:7820'])
    expect(rows[0].names).toEqual(['data.example.com (sign-in host, default app host)', '*.apps.example.com'])
    expect(rows[1].listen).toEqual(['https://0.0.0.0:7821', 'https://[::]:7821'])
    expect(rows[2].names).toBeUndefined()
    expect(rows[3]).toEqual({ key: 'store', label: 'Store', listen: ['https://0.0.0.0:7830'] })
  })

  it('leaves out what a Gateway that does not report it lacks', () => {
    expect(listeners(overview).map((r) => r.key)).toEqual(['flightsql'])
  })
})
