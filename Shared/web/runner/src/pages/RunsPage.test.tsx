import { describe, expect, it } from 'vitest'
import type { RunRecord } from '../api'
import { runDetailRows } from './RunsPage'

const run: RunRecord = {
  id: '7c1d', package: 'sales', package_version: 3, channel: 'prod', task: 'load', attempt: 1, outcome: 'failed',
  started: '2027-01-02T10:00:00Z', finished: '2027-01-02T10:01:00Z', rows: null, failed_item: null, failure: null,
}
const shown = (r: RunRecord) => Object.fromEntries(runDetailRows(r).filter(([, value]) => value !== ''))

describe("a run's detail", () => {
  it('names the named deployment a run ran in, beside its channel', () => {
    expect(shown({ ...run, deployment: 'sales-eu' })).toMatchObject({ Channel: 'prod', Deployment: 'sales-eu', Task: 'load' })
  })
  it("shows no deployment for a run in the channel's own deployment", () => {
    expect(shown({ ...run, deployment: null })).not.toHaveProperty('Deployment')
    expect(shown(run)).not.toHaveProperty('Deployment')
  })
})
