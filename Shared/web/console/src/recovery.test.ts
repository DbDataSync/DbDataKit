import { describe, expect, it } from 'vitest'
import { backupOf, codeSpans, commitLine, configRollup, expiryOf, fileGroups, findings, hostReportText, keyRows, serverOfAddress, type HostReport, type RecoveryAnswer, type RecoveryReport, type RecoveryServer } from './recovery'

const host = (service: string): HostReport => ({
  machine: {
    name: 'srv-1', settings_file: '/etc/dbdatakit/host.yaml', platform: 'linux', folders: '/etc/dbdatakit',
    master_key: { folder: '/etc/dbdatakit/host-key', protection: 'file', rotated: null }, network: 'dbdatakit', egress: null, runtime: null,
    state: { engine: 'postgres', connection: 'Host=dbdatakit-state;Password=***', container: { image: 'postgres:17', volume: 'dbdatakit-state' } },
    rollback_folder: '/var/lib/dbdatakit/rollback', releases: 'https://example.test/releases', trusted_release_commits: [],
  },
  services: [{ service, image: `dbdatakit-${service}:1`, host_folder: `/etc/dbdatakit/${service}`, data_mount: '/data', volume: `dbdatakit-${service}`, volume_mount: '/volume', publish: [8443], outbound: [] }],
})

const report = (service: string, over: Partial<RecoveryReport> = {}): RecoveryReport => ({
  service, product: `dbdatakit-${service}`, version: '0.9.0', instance_id: 'i1', machine: 'srv-1', reported_at: '2026-12-17T08:00:00Z',
  bootstrap: [{ name: 'data folder', value: '/data', note: null }], host: host(service), host_problem: null,
  keys: [
    { kind: 'service-key-ring', name: `the key ring of ${service}`, where: '/volume/secrets/keys', machine_path: `volume dbdatakit-${service}: secrets/keys`, protection: 'sealed by the host', rotated: '2026-11-01T00:00:00Z', expires: null, covered: null, note: null },
    { kind: 'service-certificate', name: `the certificate of ${service}`, where: '/volume/tls.pfx', machine_path: null, protection: null, rotated: '2026-01-01T00:00:00Z', expires: '2026-12-30T00:00:00Z', covered: null, note: null },
  ],
  configuration: [
    { kind: 'settings-file', name: 'settings', paths: [{ path: `/data/${service}.yaml`, machine_path: `/etc/dbdatakit/${service}/${service}.yaml` }], commit: null, note: null },
    { kind: 'config-copy', name: 'copy', paths: [{ path: '/volume/config', machine_path: `volume dbdatakit-${service}: config` }], commit: null, note: null },
  ],
  state: { engine: 'postgres', connection: 'Host=x;Password=***', from: 'file', modules: ['runs'], backup: { directory: '/volume/backups', machine_path: null, every_hours: 24, keep: 7, last: '2026-12-17T01:00:00Z', last_outcome: 'succeeded' }, problem: null },
  ...over,
})

const server = (id: string, r: RecoveryReport | null, over: Partial<RecoveryServer> = {}): RecoveryServer => ({ id, name: id || 'this console', product: r?.product ?? null, reachable: true, stale: false, problem: null, report: r, ...over })

const answer: RecoveryAnswer = {
  checked_at: '2026-12-17T09:00:00Z',
  catalog: {
    keys: [
      { id: 'host-master-key', title: "The host's master key", protects: 'p', kept: 'k', made: 'm', rotates: null, expires: 'never.', lost: 'Every key ring on the machine.' },
      { id: 'service-key-ring', title: "A service's key ring", protects: 'p', kept: 'k', made: 'm', rotates: null, expires: 'never.', lost: 'Every secret of the service.' },
      { id: 'service-certificate', title: "Each service's own certificate", protects: 'p', kept: 'k', made: 'm', rotates: null, expires: 'after 365 days.', lost: 'Nothing: a new one is made.' },
    ],
    configuration: [
      { id: 'host-settings', title: "The host's settings", holds: 'h', central: false, backed_up_by: 'b' },
      { id: 'settings-file', title: 'A settings file', holds: 'h', central: false, backed_up_by: 'b' },
      { id: 'config-copy', title: "A server's copy of the configuration", holds: 'h', central: true, backed_up_by: 'b' },
    ],
    backup_kinds: [
      { id: 'keys', title: 'Keys', backed_up_by: '`dbdatakit key export`' },
      { id: 'not-backed-up', title: 'Not backed up', backed_up_by: 'nothing' },
    ],
    files: [
      { owner: 'runner', place: 'volume', path: 'secrets/keys/', kind: 'keys', holds: 'The key ring.', why: null },
      { owner: 'host', place: 'host folder', path: 'host-keys/', kind: 'keys', holds: "The host's master key.", why: null },
      { owner: 'runner', place: 'volume', path: 'cache/', kind: 'not-backed-up', holds: 'The packages.', why: 'They are fetched again.' },
    ],
  },
  servers: [
    server('', report('console')),
    server('runner-a', report('runner')),
    server('gateway-a', report('gateway', { reported_at: '2026-12-10T08:00:00Z' }), { reachable: false, stale: true, problem: 'connection refused' }),
    server('proxy', null, { reachable: true, problem: 'It does not report what restoring it depends on: upgrade it.' }),
  ],
}

const now = new Date(answer.checked_at)

describe('the restore screens', () => {
  it('groups the kept files by who keeps them, in the list\'s order, each with its backup kind', () => {
    const groups = fileGroups(answer)
    expect(groups.map((g) => g.owner)).toEqual(['runner', 'host'])
    expect(groups[0].files.map((f) => [f.file.path, f.kind?.title])).toEqual([['secrets/keys/', 'Keys'], ['cache/', 'Not backed up']])
  })

  it('lists each key with the loss text of its kind, and the host\'s master key once per machine', () => {
    const rows = keyRows(answer, now)
    expect(rows.filter((r) => r.key.kind === 'host-master-key')).toHaveLength(1)
    expect(rows[0].key.kind).toBe('host-master-key')
    const rings = rows.filter((r) => r.key.kind === 'service-key-ring')
    expect(rings.map((r) => r.server.id)).toEqual(['', 'runner-a', 'gateway-a'])
    expect(rings.every((r) => r.kind?.lost === 'Every secret of the service.')).toBe(true)
    expect(rows.find((r) => r.key.kind === 'service-certificate')!.expiry).toBe('soon')
  })

  it('rolls the configuration up by kind, the host\'s settings once per machine, a central kind marked', () => {
    const rollup = configRollup(answer)
    expect(rollup.map((r) => [r.kind.id, r.kind.central, r.entries.length])).toEqual([['host-settings', false, 1], ['settings-file', false, 3], ['config-copy', true, 3]])
    expect(rollup[1].entries[1].config.paths[0].machine_path).toBe('/etc/dbdatakit/runner/runner.yaml')
  })

  it('shows a server that does not answer from its last report, and says so', () => {
    const gateway = serverOfAddress(answer, 'gateway-a')!
    expect(findings(gateway, now)[0]).toBe('It does not answer now; shown as it reported on 2026-12-10 08:00 UTC.')
    expect(findings(serverOfAddress(answer, 'proxy')!, now)).toEqual(['It does not report what restoring it depends on: upgrade it.'])
    expect(serverOfAddress(answer, 'console')!.name).toBe('this console')
  })

  it('shows the commit a server\'s copy holds, marked when it is behind or held back, and names it among what needs a look', () => {
    const copy = report('runner').configuration[1]
    const status = { keeps_copy: true, expected: 'b2c3d4e5f6a7b8', held: 'a1b2c3d4e5f6a7', behind: false, checked_at: null, problem: null, block: null }
    const held = { ...copy, commit: 'a1b2c3d4e5f6a7' }
    expect(commitLine(server('r1', null, { config_copy: status }), held)).toEqual({ text: 'commit held: a1b2c3d4e5', behind: false })

    const behind = server('r1', report('runner'), { config_copy: { ...status, behind: true } })
    expect(commitLine(behind, held)).toEqual({ text: 'commit held: a1b2c3d4e5; behind: its configuration folder\'s newest commit is b2c3d4e5f6', behind: true })
    expect(findings(behind, new Date('2026-12-17T09:00:00Z'))).toContain('Its copy of the central configuration is behind: it holds a1b2c3d4e5, and its configuration folder\'s newest commit is b2c3d4e5f6.')

    const blocked = server('r1', null, { config_copy: { ...status, block: { kind: 'conflict', message: 'r1 and the console both changed connections/crm.yaml' } } })
    expect(commitLine(blocked, held).text).toBe('commit held: a1b2c3d4e5; held back: r1 and the console both changed connections/crm.yaml')

    expect(commitLine(server('', null), { kind: 'config-repository', name: 'repo', paths: [], commit: 'c3d4e5f6a7b8c9', note: null }).text).toBe('newest commit: c3d4e5f6a7')
  })

  it('names a certificate near its end and a backup that is missing, failed or late', () => {
    expect(findings(serverOfAddress(answer, 'runner-a')!, now)).toEqual(['The certificate of runner expires on 2026-12-30 00:00 UTC.'])
    expect(expiryOf('2026-12-01T00:00:00Z', now)).toBe('expired')
    expect(expiryOf(null, now)).toBe('never')
    const state = report('runner').state!
    expect(backupOf(state, now)).toBe('ok')
    expect(backupOf({ ...state, backup: { ...state.backup, directory: null } }, now)).toBe('none')
    expect(backupOf({ ...state, backup: { ...state.backup, last: null } }, now)).toBe('never')
    expect(backupOf({ ...state, backup: { ...state.backup, last_outcome: 'failed' } }, now)).toBe('failed')
    expect(backupOf({ ...state, backup: { ...state.backup, last: '2026-12-14T00:00:00Z' } }, now)).toBe('old')
  })

  it('prints the host\'s report with the labels of the host\'s own text form', () => {
    const text = hostReportText(host('runner'))
    expect(text.split('\n').slice(0, 3)).toEqual(['machine', '  settings file           /etc/dbdatakit/host.yaml', '  platform                linux'])
    expect(text).toContain('  master key rotated      (none)\n')
    expect(text).toContain('runner\n  image                   dbdatakit-runner:1\n')
    expect(text).toContain('  published ports         8443\n')
  })

  it('draws `code` spans of the definitions as code', () => {
    expect(codeSpans('run `dbdatakit key rotate` now')).toEqual([{ code: false, text: 'run ' }, { code: true, text: 'dbdatakit key rotate' }, { code: false, text: ' now' }])
  })
})
