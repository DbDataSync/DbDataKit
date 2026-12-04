import { describe, expect, it } from 'vitest'
import type { Overview } from '../types'
import { versionNote } from './OverviewPage'

const overview: Overview = {
  product: 'dbdatagateway', version: '1.2.0', instance_id: 'gw1', started: '2026-12-04T08:00:00Z', uptime_seconds: 120,
  flightsql: { listen: ['https://0.0.0.0:7821', 'https://[::]:7821'] },
  data_sources: 1, users: 0, windows_accounts: 0, pass_through: false, jwt: true, sessions: 0, running_queries: 0,
  waiting_for_a_slot: 0, refused_for_want_of_a_slot_total: 0, locked_out_clients: 0, failures_last_hour: 0,
}

describe('the overview', () => {
  it('names every address Flight SQL listens on, read from the nested flightsql.listen', () => {
    expect(versionNote(overview)).toBe('Version 1.2.0, up 2 min, serving Flight SQL on https://0.0.0.0:7821, https://[::]:7821.')
  })
})
