import { describe, expect, it } from 'vitest'
import { backupRow, certificateRow, groupLinkRow, linkRow, serverRow, unlinkedRow, duration, loadRows, NOTICE_WINDOW_MS, gatewayRow, runnerGoneRow, runnerTaskRow, sortRows } from './monitoring'
import type { InstanceSummary } from './api'
import type { RecoveryServer } from './recovery'
import { PRODUCT } from '@dbdatakit/shell'

const server = (id: string, name: string, product: string): InstanceSummary => ({ id, name, url: 'https://x', product, version: '1', apiVersion: 1, reachable: true, ready: true, problem: null, joinedAt: null })
const gateway = server('p1', 'Gateway prod', PRODUCT.gateway)
const runner = server('r1', 'Runner prod', PRODUCT.runner)
const task = { package: 'orders', channel: 'prod', task: 'extract', paused: false, running: 0, last_run: { outcome: 'succeeded' } }

describe('monitoring rows', () => {
  it('writes durations a person reads', () => {
    expect(duration(10_000)).toBe('under a minute')
    expect(duration(5 * 60_000)).toBe('5 min')
    expect(duration(3 * 3_600_000)).toBe('3 h')
    expect(duration(72 * 3_600_000)).toBe('3 days')
  })

  it('shows a Gateway notice as a row of its own, with no buttons to act on, after what failed', () => {
    const notice = gatewayRow(gateway, { id: 7, kind: 'LoginLockedOut', created: '2026-10-30T10:00:00Z', message: 'The user reader from 10.0.0.5 is locked out for 15 minutes.' })
    expect(notice).toMatchObject({ state: 'event', kind: 'event', product: PRODUCT.gateway, subject: 'Login locked out', target: null, key: 'p1/notice/7' })
    expect(gatewayRow(gateway, { id: 8, kind: 'SomethingNew', created: '', message: 'm' }).subject).toBe('SomethingNew')
    const rows = sortRows([
      runnerTaskRow(runner, task),
      notice,
      runnerTaskRow(runner, { ...task, task: 'load', last_run: { outcome: 'failed' } }),
    ])
    expect(rows.map((r) => r.state)).toEqual(['failed', 'event', 'ok'])
  })
})

describe('loading the rows of a Gateway', () => {
  const now = Date.parse('2026-10-30T12:00:00Z')
  const feed = [
    { id: 1, kind: 'StatementRefused', created: '2026-10-28T12:00:00Z', message: 'too old' },
    { id: 2, kind: 'LimitReached', created: '2026-10-30T09:00:00Z', message: 'older' },
    { id: 3, kind: 'LoginLockedOut', created: '2026-10-30T11:00:00Z', message: 'newer' },
  ]

  it('asks the feed through the relay and keeps the last day, newest first', async () => {
    const asked: string[] = []
    const real = globalThis.fetch
    globalThis.fetch = (async (url: string) => { asked.push(String(url)); return new Response(JSON.stringify({ notifications: feed }), { status: 200, headers: { 'content-type': 'application/json' } }) }) as typeof fetch
    try {
      const { rows, problems } = await loadRows([gateway], now)
      expect(asked).toEqual(['/relay/p1/api/v1/links', '/relay/p1/api/v1/certificate', '/relay/p1/api/v1/notifications'])
      expect(problems).toEqual([])
      expect(rows.map((r) => r.detail)).toEqual(['newer', 'older'])
      expect(NOTICE_WINDOW_MS).toBe(86_400_000)
    } finally { globalThis.fetch = real }
  })

  it('asks nothing of a paired server of a deleted product (Build, Sync, Store): the Servers page says where its work went', async () => {
    const asked: string[] = []
    const real = globalThis.fetch
    globalThis.fetch = (async (url: string) => { asked.push(String(url)); return new Response('{}', { status: 410 }) }) as typeof fetch
    try {
      const { rows, problems } = await loadRows([server('b1', 'Build', 'dbdatabuild'), server('s1', 'Sync', 'dbdatasync'), server('st1', 'Store', 'dbdatastore')], now)
      expect(asked).toEqual([])
      expect(rows).toEqual([])
      expect(problems).toEqual([])
    } finally { globalThis.fetch = real }
  })
})

describe('certificate rows', () => {
  it('shows a certificate that is inside its renewal window or has expired, and nothing for one that is fine', () => {
    const fine = { present: true, subject: 'gw.example', days_left: 80, needs_renewal: false, renew_before_days: 30 }
    expect(certificateRow(gateway, fine)).toBeNull()
    expect(certificateRow(gateway, { ...fine, days_left: 12, needs_renewal: true })).toMatchObject({ state: 'expiring', kind: 'certificate', target: null, product: PRODUCT.gateway, detail: 'The certificate for gw.example ends in 12 days' })
    expect(certificateRow(gateway, { ...fine, days_left: 1, needs_renewal: true })?.detail).toBe('The certificate for gw.example ends in 1 day')
    expect(certificateRow(gateway, { ...fine, days_left: -3, needs_renewal: true })).toMatchObject({ state: 'failed', detail: 'The certificate for gw.example expired 3 days ago' })
    expect(certificateRow(gateway, { present: false, renew_before_days: 30 })).toBeNull()
  })

  it('sorts after a runner that is gone and before a Gateway notice', () => {
    const rows = sortRows([gatewayRow(gateway, { id: 1, kind: 'LimitReached', created: 't', message: 'm' }), certificateRow(gateway, { present: true, days_left: 5, needs_renewal: true, renew_before_days: 30 })!, runnerGoneRow(runner, { id: 'i2', host: 'box-2', live: false, state: 'Gone' })])
    expect(rows.map((r) => r.state)).toEqual(['gone', 'expiring', 'event'])
  })
})

describe('a server that is down', () => {
  it('is a failure row with the reason, for any kind of server, and a server that answers and is ready is none', () => {
    const workspace = server('w1', 'Authoring', PRODUCT.workspace)
    expect(serverRow({ ...workspace, reachable: false, problem: 'connection refused' })).toMatchObject({ state: 'failed', product: PRODUCT.workspace, kind: 'server', target: null, detail: 'The server does not answer: connection refused' })
    expect(serverRow({ ...workspace, reachable: false, problem: null })?.detail).toBe('The server does not answer: no answer')
    expect(serverRow({ ...workspace, ready: false, problem: 'state database missing' })?.detail).toBe('The server answers that it is not ready: state database missing')
    expect(serverRow({ ...workspace, product: null, reachable: false })?.product).toBe('unknown')
    expect(serverRow({ ...workspace, product: 'dbdatasync', reachable: false })?.product).toBe('unknown')
    expect(serverRow(workspace)).toBeNull()
    expect(serverRow({ ...workspace, ready: null })).toBeNull()
  })
})

describe('runner rows', () => {
  it('shows a task that failed, waits, has a problem, is held or runs', () => {
    expect(runnerTaskRow(runner, task)).toMatchObject({ state: 'ok', subject: 'orders/prod/extract', target: { runnerTask: { package: 'orders', channel: 'prod', task: 'extract' } } })
    expect(runnerTaskRow(runner, { ...task, last_run: { outcome: 'failed' } })).toMatchObject({ state: 'failed', detail: 'The last run failed' })
    expect(runnerTaskRow(runner, { ...task, last_run: { outcome: 'completed_with_failures' } }).detail).toBe('The last run completed with failures')
    expect(runnerTaskRow(runner, { ...task, waiting_reason: "No live runner has the label 'gpu'" })).toMatchObject({ state: 'failed', detail: "No live runner has the label 'gpu'" })
    expect(runnerTaskRow(runner, { ...task, problem: 'cannot start' })).toMatchObject({ state: 'failed', detail: 'cannot start' })
    expect(runnerTaskRow(runner, { ...task, paused: true, paused_by: 'Ada' })).toMatchObject({ state: 'paused', held: true, detail: 'Paused by Ada' })
    expect(runnerTaskRow(runner, { ...task, running: 1 }).state).toBe('running')
    expect(runnerTaskRow(runner, { ...task, last_run: null })).toMatchObject({ state: 'ok', detail: 'No run yet' })
  })

  it('shows a runner that is gone right after the failures, with no buttons', () => {
    const gone = runnerGoneRow(runner, { id: 'i2', host: 'box-2', live: false, state: 'Gone' })
    expect(gone).toMatchObject({ state: 'gone', kind: 'instance', target: null, detail: 'The runner stopped' })
    expect(runnerGoneRow(runner, { id: 'i3', host: 'box-3', live: false, state: 'Running' }).detail).toBe('The runner stopped reporting')
    const rows = sortRows([runnerTaskRow(runner, task), gone, runnerTaskRow(runner, { ...task, last_run: { outcome: 'failed' } })])
    expect(rows.map((r) => r.state)).toEqual(['failed', 'gone', 'ok'])
  })

  it('shows a runner task the runner does not schedule as the publishing product\'s', () => {
    const quiet = { package: 'sales', channel: 'prod', task: 'refresh', paused: false, running: false, last_run: null }
    expect(runnerTaskRow(runner, quiet)).toMatchObject({ owner: 'runner' })
    expect(runnerTaskRow(runner, { ...quiet, owner: 'old' }).detail).toContain('Scheduled by the publishing product, not by this runner')
    expect(runnerTaskRow(runner, { ...quiet, owner: 'observe' }).detail).toContain('observed by this runner')
  })
})

describe('the certificate of every kind of server and of the console (UI10)', () => {
  const near = { present: true, subject: 'CN=runner.example', days_left: 9, needs_renewal: true, renew_before_days: 30 }
  const answering = (certificate: object | null) => async (url: string) => {
    if (String(url).endsWith('/api/v1/certificate')) return certificate === null ? new Response('{}', { status: 404 }) : new Response(JSON.stringify(certificate), { status: 200, headers: { 'content-type': 'application/json' } })
    return new Response(JSON.stringify({ projects: [], tasks: [], instances: [], notifications: [] }), { status: 200, headers: { 'content-type': 'application/json' } })
  }

  it('shows a Runner, a Workspace and a Gateway near the end of its certificate, with the product it is, and the subject without CN=', () => {
    for (const product of [PRODUCT.runner, PRODUCT.workspace, PRODUCT.gateway] as const)
      expect(certificateRow(server('x1', 'S', product), near)).toMatchObject({ product, state: 'expiring', kind: 'certificate', detail: 'The certificate for runner.example ends in 9 days' })
  })

  it('reads the route of each server and of the console, and shows a row only for a certificate that is near its end', async () => {
    const asked: string[] = []
    const real = globalThis.fetch
    globalThis.fetch = (async (url: string) => { asked.push(String(url)); return answering(near)(url) }) as typeof fetch
    try {
      const servers = [server('w1', 'Workspace', PRODUCT.workspace), server('r1', 'Runner', PRODUCT.runner)]
      const { rows } = await loadRows(servers, Date.now(), true)
      expect(asked.filter((u) => u.endsWith('/api/v1/certificate')).sort()).toEqual(['/api/v1/certificate', '/relay/r1/api/v1/certificate', '/relay/w1/api/v1/certificate'])
      expect(rows.filter((r) => r.kind === 'certificate').map((r) => r.serverName).sort()).toEqual(['Runner', 'This console', 'Workspace'])
      expect(rows.find((r) => r.server === 'console')).toMatchObject({ product: PRODUCT.console, key: 'console/certificate' })
    } finally { globalThis.fetch = real }
  })

  it('shows nothing for a server or console that has no such route, and never reports a problem for it', async () => {
    const real = globalThis.fetch
    globalThis.fetch = answering(null) as unknown as typeof fetch
    try {
      const { rows, problems } = await loadRows([server('w1', 'Workspace', PRODUCT.workspace)], Date.now(), true)
      expect(rows).toEqual([])
      expect(problems).toEqual([])
    } finally { globalThis.fetch = real }
  })
})

describe('link rows', () => {
  const link = { link: 'policy', peer: 'console', last_success: '2026-12-20T10:00:00Z', last_failure: '2026-12-22T10:00:00Z', failing_since: '2026-12-20T11:00:00Z', reason: 'network', message: 'no answer', deadline: '2026-12-27T10:00:00Z', at_deadline: 'it refuses secret reads', severity: null, finding: null }

  it('shows a link as failed a day before its deadline, as a warning after an hour of failure, and OK otherwise', () => {
    expect(linkRow(runner, { ...link, severity: 'error', finding: 'The policy from console has failed since ...' })).toMatchObject({ kind: 'link', state: 'failed', subject: 'policy: console', detail: 'The policy from console has failed since ...', key: 'r1/link/policy/console', target: null })
    expect(linkRow(runner, { ...link, severity: 'warning', finding: 'failing' }).state).toBe('warning')
    const fine = linkRow(runner, { ...link, last_failure: null, failing_since: null, reason: null })
    expect(fine.state).toBe('ok')
    expect(fine.detail).toContain('it refuses secret reads at')
  })

  it('sorts a warning after what failed and before a certificate near its end', () => {
    const rows = sortRows([certificateRow(gateway, { present: true, subject: 'CN=x', days_left: 3, needs_renewal: true, renew_before_days: 14 }), linkRow(runner, { ...link, severity: 'warning', finding: 'w' }), linkRow(runner, { ...link, severity: 'error', finding: 'e' })].filter((r): r is NonNullable<typeof r> => r !== null))
    expect(rows.map((r) => r.state)).toEqual(['failed', 'warning', 'expiring'])
  })
})

describe('a group with no partner', () => {
  const warning = 'The Gateway group edge is linked with no Runner group, so it cannot ask one to run a task and no Runner group tells it of changed data. Link it with a Runner group on the Servers page.'

  it('shows a Gateway or Runner group with no partner, and a link that is not whole, as a warning', () => {
    expect(unlinkedRow({ id: 'g1', server: 'Edge', kind: 'gateway', group: 'edge', warning })).toMatchObject({ key: 'g1/partner', product: PRODUCT.gateway, kind: 'link', state: 'warning', detail: warning, target: null })
    expect(unlinkedRow({ id: 'r1', server: 'Runner', kind: 'runner', group: 'eu', warning: 'w' }).product).toBe(PRODUCT.runner)
    const link = { runnerGroup: 'eu', gatewayGroup: 'edge', runnerId: 'r1', runner: 'Runner', gatewayId: 'g1', gateway: 'Edge', allowed: true, problem: null }
    expect(groupLinkRow(link)).toBeNull()
    expect(groupLinkRow({ ...link, allowed: false, problem: 'The trust policy has no rule' })).toMatchObject({ server: 'g1', serverName: 'Edge', state: 'warning', subject: 'Partner group: runner/eu', detail: 'The trust policy has no rule' })
  })

  it("reads the console's links with its own rows", async () => {
    const asked: string[] = []
    const real = globalThis.fetch
    globalThis.fetch = (async (url: string) => {
      asked.push(String(url))
      const body = String(url) === '/api/instances/links' ? { links: [], unlinked: [{ id: 'g1', server: 'Edge', kind: 'gateway', group: 'edge', warning }] } : { links: [] }
      return new Response(JSON.stringify(body), { status: 200, headers: { 'content-type': 'application/json' } })
    }) as typeof fetch
    try {
      const { rows } = await loadRows([], Date.now(), true)
      expect(asked).toContain('/api/instances/links')
      expect(rows.filter((r) => r.key === 'g1/partner').map((r) => r.detail)).toEqual([warning])
    } finally { globalThis.fetch = real }
  })
})

describe('the age of each server\'s snapshot in the backup set', () => {
  const now = new Date('2027-01-02T12:00:00Z')
  const runner = (backup: Partial<RecoveryServer['report'] & object> | null, last: string | null, outcome: string | null = 'succeeded', directory: string | null = '/backup') => ({
    id: 'r1', name: 'runner-1', product: PRODUCT.runner, reachable: true, stale: false, problem: null,
    report: backup === null ? null : { state: { backup: { directory, machine_path: null, every_hours: 24, keep: 7, last, last_outcome: outcome } } },
  }) as unknown as RecoveryServer

  it('shows how old the newest snapshot is', () => {
    const row = backupRow(runner({}, '2027-01-02T09:00:00Z'), now)!
    expect(row.kind).toBe('backup')
    expect(row.state).toBe('ok')
    expect(row.detail).toContain(`The newest snapshot is ${duration(3 * 3600_000)} old`)
  })

  it('warns when the snapshot is more than twice its interval old or no folder is set, and fails when the last one failed; a server with none yet is fine', () => {
    expect(backupRow(runner({}, '2026-12-30T12:00:00Z'), now)!.state).toBe('warning')
    expect(backupRow(runner({}, null), now)!.state).toBe('ok')
    expect(backupRow(runner({}, '2027-01-02T09:00:00Z', 'failed'), now)!.state).toBe('failed')
    expect(backupRow(runner({}, null, null, null), now)!.detail).toContain('no backup folder is set')
  })

  it('says why the last snapshot was refused, and why a server writes none although the set names a folder', () => {
    const refused = runner({}, '2027-01-02T09:00:00Z', 'failed')
    refused.report!.state!.backup.last_failure = 'No snapshot was written: the disk of the backup folder has 200 MiB free, and a snapshot needs 1.2 GiB'
    expect(backupRow(refused, now)!.detail).toContain('the disk of the backup folder has 200 MiB free')
    const inside = runner({}, null, null, null)
    inside.report!.state!.problem = "The backup set's folder '/srv/data' puts this server's snapshots inside its own volume"
    const row = backupRow(inside, now)!
    expect([row.state, row.detail]).toEqual(['warning', "The backup set's folder '/srv/data' puts this server's snapshots inside its own volume"])
  })

  it('shows nothing for a server that reported no state', () => {
    expect(backupRow(runner(null, null), now)).toBeNull()
  })
})
