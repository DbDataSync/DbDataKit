import { describe, expect, it } from 'vitest'
import { commonText, connectionOf, copyRows, keepStale, lagText, switchPrimary, switchRefusal, type CopyRow, type Loaded, type TrackingDocument, type TrackingDivergence } from './tracking'
import type { InstanceSummary } from './api'
import { PRODUCT } from '@dbdatakit/shell'

const server = (id: string, name: string, product: string): InstanceSummary => ({ id, name, url: 'https://x', product, version: '1', apiVersion: 1, reachable: true, ready: true, problem: null, pairedAt: null })
const build = server('b1', 'Runner prod', PRODUCT.runner)
const identity = 'buildtracking:mssql://sql01/wh.dbdatabuild.tracking@sales'
const point = (key: string, time: string) => ({ order: 1, key, time })
const divergence = (over: Partial<TrackingDivergence> = {}): TrackingDivergence => ({ id: 1, identity, stream: 'run_log', status: 'open', open: true, reason: 'the target has fewer rows', common: point('a|1', '2026-11-10T10:00:00.0000000Z'), primary_high: point('a|2', '2026-11-10T10:05:00.0000000Z'), copy_high: point('a|9', '2026-11-10T11:00:00.0000000Z'), diverged_at: '2026-11-10T12:00:00Z', resolved_at: null, resolved_by: null, ...over })
const doc = (over: Partial<TrackingDocument> = {}): TrackingDocument => ({
  mode: 'both', primary: 'target', divergences: [],
  copies: [{ identity, streams: [{ stream: 'run_log', rows: 5, checkpoint: point('a|1', '2026-11-10T10:00:00.0000000Z'), diverged: false }, { stream: 'ddl_log', rows: 2, checkpoint: point('b|1', '2026-11-10T10:30:00.0000000Z'), diverged: false }, { stream: 'block_log', rows: 0, checkpoint: null, diverged: false }] }],
  ...over,
})

describe('a copy of a connection', () => {
  it('names the connection the identity ends with, the mode and primary, the rows and the newest copied row', () => {
    expect(connectionOf(identity)).toBe('sales')
    const [row] = copyRows(build, doc())
    expect(row).toMatchObject({ connection: 'sales', mode: 'both', primary: 'target', streams: 3, rows: 7, newest: '2026-11-10T10:30:00.0000000Z', product: PRODUCT.runner, open: [] })
  })

  it('carries the open divergences of its identity only', () => {
    const rows = copyRows(server('r1', 'Runner', PRODUCT.runner), doc({ divergences: [divergence(), divergence({ id: 2, open: false, status: 'archived' }), divergence({ id: 3, identity: 'other@x' })] }))
    expect(rows[0].product).toBe(PRODUCT.runner)
    expect(rows[0].open.map((d) => d.id)).toEqual([1])
  })

  it('has no newest row while nothing was copied', () => {
    const [row] = copyRows(build, doc({ copies: [{ identity, streams: [{ stream: 'run_log', rows: 0, checkpoint: null, diverged: false }] }] }))
    expect(row.newest).toBeNull()
    expect(lagText(row.newest, Date.now())).toBe('Nothing copied yet')
  })
})

describe('the lag in words', () => {
  const now = Date.parse('2026-11-10T12:00:00Z')
  it('counts from the newest copied row', () => {
    expect(lagText('2026-11-10T11:59:40.0000000Z', now)).toBe('Newest row under a minute old')
    expect(lagText('2026-11-10T11:30:00.0000000Z', now)).toBe('Newest row 30 min old')
    expect(lagText('2026-11-10T06:00:00.0000000Z', now)).toBe('Newest row 6 h old')
    expect(lagText('2026-11-05T12:00:00.0000000Z', now)).toBe('Newest row 5 days old')
  })
})

describe('a divergence', () => {
  it('says where the sides part, or that they share nothing', () => {
    expect(commonText(divergence())).toContain('a|1')
    expect(commonText(divergence({ common: null }))).toContain('share no row')
  })
})

describe('switching the primary', () => {
  const [base] = copyRows(build, doc())
  const nothing: Loaded['problems'] = []

  it('is refused while the server that holds the copy is down, naming it', () => {
    expect(switchPrimary(base, [{ server: 'Runner prod', message: 'No answer' }]).message).toMatch(/Runner prod does not answer/)
    expect(switchPrimary({ ...base, stale: true }, nothing).message).toMatch(/Runner prod does not answer/)
  })

  it('is refused while a divergence is open, naming the streams', () => {
    expect(switchPrimary({ ...base, open: [divergence()] }, nothing).message).toMatch(/open divergence \(run_log\)/)
  })

  it('is refused with one side only', () => {
    expect(switchPrimary({ ...base, mode: 'target', primary: null }, nothing).message).toMatch(/one side only/)
  })

  it('is sent to the package when the checks made here pass, since a runner\'s primary is the project\'s', () => {
    expect(switchRefusal(base, nothing)).toMatch(/package it runs/)
    expect(switchPrimary(base, nothing)).toEqual({ done: false, message: switchRefusal(base, nothing) })
  })
})

describe('a server that stops answering', () => {
  it('keeps its copies on the page, marked stale, and leaves the others as they are', () => {
    const rows: CopyRow[] = [...copyRows(build, doc()), ...copyRows(server('r1', 'Runner', PRODUCT.runner), doc())]
    const kept = keepStale(rows, { rows: [rows[1]], divergences: [], problems: [{ server: 'Runner prod', message: 'No answer' }] })
    expect(kept.rows.map((r) => [r.serverName, r.stale ?? false])).toEqual([['Runner', false], ['Runner prod', true]])
  })
})
