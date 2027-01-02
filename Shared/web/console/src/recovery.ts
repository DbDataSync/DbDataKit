import { request, SUCCEEDED } from '@dbdatakit/shell'

/** A value a server reads before it reaches its state or the console. */
export interface RecoveryItem { name: string; value: string | null; note: string | null }

/** A key or certificate a server holds or depends on, as the server reports it. */
export interface RecoveryKey {
  kind: string
  name: string
  where: string | null
  machine_path: string | null
  protection: string | null
  rotated: string | null
  expires: string | null
  covered: boolean | null
  note: string | null
}

/** A piece of configuration a server keeps, with its files as the server sees them and, under the host, where they are on the machine. */
export interface RecoveryConfig {
  kind: string
  name: string
  paths: { path: string; machine_path: string | null }[]
  commit: string | null
  note: string | null
}

/** A server's state database and its backup. */
export interface RecoveryState {
  engine: string | null
  connection: string | null
  from: string | null
  modules: string[]
  backup: { directory: string | null; machine_path: string | null; every_hours: number | null; keep: number | null; last: string | null; last_outcome: string | null; last_failure?: string | null }
  problem: string | null
}

/** The host's part of a report: the machine, and each service on it the host told the caller of. */
export interface HostReport {
  machine: {
    name: string
    settings_file: string
    platform: string
    folders: string
    master_key: { folder: string; protection: string; rotated: string | null }
    network: string
    egress: string | null
    runtime: string | null
    state: { engine: string; connection: string; container: { image: string; volume: string } | null } | null
    rollback_folder: string
    releases: string
    trusted_release_commits: string[]
  }
  services: { service: string; image: string; host_folder: string; data_mount: string; volume: string; volume_mount: string; publish: number[]; outbound: string[] }[]
}

/** One server's report of what restoring it depends on (`GET /api/v1/recovery`). */
export interface RecoveryReport {
  service: string
  product: string
  version: string
  instance_id: string | null
  machine: string
  reported_at: string
  bootstrap: RecoveryItem[]
  host: HostReport | null
  host_problem: string | null
  keys: RecoveryKey[]
  configuration: RecoveryConfig[]
  state: RecoveryState | null
}

/**
 * Where a server's copy of its configuration folder stands, as the console last found it (the History page's Servers card shows the
 * same): the newest commit of the folder, the commit it holds, and what holds it back until a person acts.
 */
export interface ConfigCopyStatus {
  keeps_copy: boolean
  expected: string | null
  held: string | null
  behind: boolean
  checked_at: string | null
  problem: string | null
  block: { kind: string; message: string } | null
}

/** A server as the restore screens list it: the console first, then each server it manages, with its report or its last one. */
export interface RecoveryServer {
  id: string
  name: string
  product: string | null
  address?: string
  reachable: boolean
  /** The report shown is the last one the server gave, because it did not answer now. */
  stale: boolean
  problem: string | null
  report: RecoveryReport | null
  /** Its copy of the central configuration as the console last found it; absent for the console itself. */
  config_copy?: ConfigCopyStatus | null
}

/** One kind of key or certificate, from the one definition the docs use too: each text is Markdown, a line starting `- ` an item of a list. */
export interface KeyKind { id: string; title: string; protects: string; kept: string; made: string; rotates: string | null; expires: string | null; lost: string }

/** One kind of configuration. */
export interface ConfigKind { id: string; title: string; holds: string; central: boolean; backed_up_by: string }

/** One way a kind of file is backed up. */
export interface BackupKind { id: string; title: string; backed_up_by: string }

/** One file or folder the suite keeps, from the list a test holds every written path to. */
export interface KeptFile { owner: string; place: string; path: string; kind: string; holds: string; why: string | null }

/** What `GET /api/recovery` answers. */
export interface RecoveryAnswer {
  checked_at: string
  catalog: { keys: KeyKind[]; configuration: ConfigKind[]; backup_kinds: BackupKind[]; files: KeptFile[] }
  servers: RecoveryServer[]
}

export const recoveryApi = {
  all: () => request<RecoveryAnswer>('/api/recovery'),
}

/** The days before its end at which a certificate is said to need renewing; the servers renew by the same. */
export const RENEW_BEFORE_DAYS = 30

const DAY = 24 * 60 * 60 * 1000

/** Whether a key's end is passed, near, far, or never comes. */
export function expiryOf(expires: string | null, now: Date): 'never' | 'expired' | 'soon' | 'ok' {
  if (!expires) return 'never'
  const left = (new Date(expires).getTime() - now.getTime()) / DAY
  return left < 0 ? 'expired' : left <= RENEW_BEFORE_DAYS ? 'soon' : 'ok'
}

/** A date for a person: the day and the time in UTC, or a dash. */
export function when(at: string | null | undefined): string {
  if (!at) return '–'
  const d = new Date(at)
  return Number.isNaN(d.getTime()) ? at : `${d.toISOString().slice(0, 10)} ${d.toISOString().slice(11, 16)} UTC`
}

/** One row of the Keys and certificates screen: a server's key with the definition of its kind. */
export interface KeyRow { server: RecoveryServer; key: RecoveryKey; kind: KeyKind | undefined; expiry: ReturnType<typeof expiryOf> }

/** Every key of every server that reported, in the order of the definitions, then by server. */
export function keyRows(answer: RecoveryAnswer, now: Date): KeyRow[] {
  const order = new Map(answer.catalog.keys.map((k, i) => [k.id, i]))
  const rows = answer.servers.flatMap((server) => (server.report?.keys ?? []).map((key) => ({ server, key, kind: answer.catalog.keys.find((k) => k.id === key.kind), expiry: expiryOf(key.expires, now) })))
  // the host's master key is the machine's: each machine once, from the first report that carries the host's part
  const machines = new Set<string>()
  for (const server of answer.servers) {
    const host = server.report?.host
    if (!host || machines.has(host.machine.name)) continue
    machines.add(host.machine.name)
    rows.push({
      server,
      key: {
        kind: 'host-master-key', name: `the master key of ${host.machine.name}`, where: host.machine.master_key.folder, machine_path: host.machine.master_key.folder,
        protection: host.machine.master_key.protection === 'tpm' ? 'sealed to the machine\'s TPM' : 'a file only root can read',
        rotated: host.machine.master_key.rotated ?? null, expires: null, covered: null, note: null,
      },
      kind: answer.catalog.keys.find((k) => k.id === 'host-master-key'),
      expiry: 'never',
    })
  }
  return rows.sort((a, b) => (order.get(a.key.kind) ?? 99) - (order.get(b.key.kind) ?? 99))
}

/** One kind of configuration rolled up over every server: how many servers keep it and their files, behind the kind's own definition. */
export interface ConfigRollup {
  kind: ConfigKind
  entries: { server: RecoveryServer; config: RecoveryConfig }[]
}

/** The configuration of every server, one roll-up per kind that any server keeps, in the order of the definitions. The host's settings file is one per machine. */
export function configRollup(answer: RecoveryAnswer): ConfigRollup[] {
  const entries = answer.servers.flatMap((server) => (server.report?.configuration ?? []).map((config) => ({ server, config })))
  const machines = new Set<string>()
  for (const server of answer.servers) {
    const host = server.report?.host
    if (!host || machines.has(host.machine.name)) continue
    machines.add(host.machine.name)
    entries.push({ server, config: { kind: 'host-settings', name: `the host's settings of ${host.machine.name}`, paths: [{ path: host.machine.settings_file, machine_path: host.machine.settings_file }], commit: null, note: null } })
  }
  return answer.catalog.configuration
    .map((kind) => ({ kind, entries: entries.filter((e) => e.config.kind === kind.id) }))
    .filter((r) => r.entries.length > 0)
}

/** The commit a central kind's files are, for a person: what a server's copy holds beside the newest commit of its configuration folder, or the repository's newest commit. */
export function commitLine(server: RecoveryServer, config: RecoveryConfig): { text: string; behind: boolean } {
  const short = (sha: string | null | undefined) => (sha ? sha.slice(0, 10) : 'none')
  if (config.kind === 'config-repository') return { text: `newest commit: ${short(config.commit)}`, behind: false }
  const copy = server.config_copy
  const held = `commit held: ${short(config.commit ?? copy?.held)}`
  if (copy?.block) return { text: `${held}; held back: ${copy.block.message}`, behind: true }
  if (copy?.behind) return { text: `${held}; behind: its configuration folder's newest commit is ${short(copy.expected)}`, behind: true }
  return { text: held, behind: false }
}

/** The state of a server's backup in one word: none set, the last failed, none taken yet, older than twice its interval, or fine. */
export function backupOf(state: RecoveryState | null, now: Date): 'none' | 'failed' | 'never' | 'old' | 'ok' {
  if (!state?.backup.directory) return 'none'
  if (!state.backup.last) return 'never'
  if (state.backup.last_outcome && state.backup.last_outcome !== SUCCEEDED) return 'failed'
  const age = (now.getTime() - new Date(state.backup.last).getTime()) / (60 * 60 * 1000)
  return age > 2 * (state.backup.every_hours ?? 24) ? 'old' : 'ok'
}

/** What needs a person's look on a server before a restore would work, each as a sentence; empty when nothing does. */
export function findings(server: RecoveryServer, now: Date): string[] {
  const found: string[] = []
  if (!server.reachable || server.problem) found.push(server.stale ? `It does not answer now; shown as it reported on ${when(server.report?.reported_at)}.` : server.problem ?? 'It does not answer.')
  const report = server.report
  if (!report) return found
  if (report.host_problem) found.push(report.host_problem)
  for (const key of report.keys) {
    const e = expiryOf(key.expires, now)
    if (e === 'expired') found.push(`${capital(key.name)} expired on ${when(key.expires)}.`)
    else if (e === 'soon') found.push(`${capital(key.name)} expires on ${when(key.expires)}.`)
    if (key.covered === false) found.push(`${capital(key.name)}: no backup covers it.`)
  }
  switch (backupOf(report.state, now)) {
    case 'none': if (report.state) found.push('It writes no snapshot: set the backup set\'s folder on this page (State), or run it under the host service, which gives it one.'); break
    case 'never': found.push('Its state backup has not run yet.'); break
    case 'failed': found.push(`Its last state backup ${report.state?.backup.last_outcome} on ${when(report.state?.backup.last)}${report.state?.backup.last_failure ? `: ${report.state.backup.last_failure}` : '.'}`); break
    case 'old': found.push(`Its last state backup is from ${when(report.state?.backup.last)}, more than twice its interval ago.`); break
  }
  if (report.state?.problem) found.push(report.state.problem)
  const copy = server.config_copy
  if (copy?.block) found.push(`Its configuration is held back: ${copy.block.message}`)
  else if (copy?.behind) found.push(`Its copy of the central configuration is behind: it holds ${copy.held?.slice(0, 10) ?? 'none'}, and its configuration folder's newest commit is ${copy.expected?.slice(0, 10) ?? 'none'}.`)
  return found
}

/** The servers, with the one an address names first; the console is the one whose id is empty, named `console` in an address. */
export function serverOfAddress(answer: RecoveryAnswer, id: string | undefined): RecoveryServer | undefined {
  return answer.servers.find((s) => (s.id || 'console') === id)
}

/** The address part of a server: its id, or `console` for the console. */
export const addressOf = (server: RecoveryServer) => server.id || 'console'

function capital(text: string) {
  return text.charAt(0).toUpperCase() + text.slice(1)
}

/** Text with `code` spans, split so the spans can be drawn as code. */
export function codeSpans(text: string): { code: boolean; text: string }[] {
  return text.split(/(`[^`]+`)/).filter((p) => p.length > 0).map((p) => (p.startsWith('`') && p.endsWith('`') && p.length > 1 ? { code: true, text: p.slice(1, -1) } : { code: false, text: p }))
}

/** One section of the host's report as the host's text form lays it out: a heading and its lines. */
export interface ReportSection { heading: string; lines: [string, string][] }

const shown = (value: unknown): string =>
  value === null || value === undefined ? '(none)' : Array.isArray(value) ? (value.length === 0 ? '(none)' : value.join(', ')) : String(value)

/** The host's report in the sections and with the labels of the host's own text form (`HostConfigReport.Text`), so the Bootstrap screen and the machine read the same. */
export function hostReportSections(host: HostReport): ReportSection[] {
  const m = host.machine
  const sections: ReportSection[] = [{
    heading: 'machine',
    lines: [
      ['settings file', shown(m.settings_file)],
      ['platform', shown(m.platform)],
      ['folders', shown(m.folders)],
      ['master key', shown(m.master_key?.folder)],
      ['master key protection', shown(m.master_key?.protection)],
      ['master key rotated', shown(m.master_key?.rotated)],
      ['network', shown(m.network)],
      ['egress image', shown(m.egress)],
      ['runtime image', shown(m.runtime)],
      ['state engine', shown(m.state?.engine)],
      ['state connection', shown(m.state?.connection)],
      ['state container', shown(m.state?.container?.image)],
      ['way back folder', shown(m.rollback_folder)],
      ['trusted commits', shown(m.trusted_release_commits)],
    ],
  }]
  for (const s of host.services) {
    sections.push({
      heading: s.service,
      lines: [
        ['image', shown(s.image)],
        ['host folder', shown(s.host_folder)],
        ['mounted at', shown(s.data_mount)],
        ['volume', shown(s.volume)],
        ['volume mounted at', shown(s.volume_mount)],
        ['published ports', shown(s.publish)],
        ['outbound', shown(s.outbound)],
      ],
    })
  }
  return sections
}

/** The sections as plain text, laid out as the command lays them out: a heading, then each label padded to 24 characters. */
export function hostReportText(host: HostReport): string {
  return hostReportSections(host).map((s) => `${s.heading}\n${s.lines.map(([k, v]) => `  ${k.padEnd(24)}${v}\n`).join('')}`).join('')
}

/** The files of one service, the signer, the host or a volume the host makes, with the kind of each. */
export interface FileGroup { owner: string; files: { file: KeptFile; kind: BackupKind | undefined }[] }

/** Every file and folder the suite keeps, one group per owner in the list's order, each file with its backup kind. */
export function fileGroups(answer: RecoveryAnswer): FileGroup[] {
  const kinds = new Map(answer.catalog.backup_kinds.map((k) => [k.id, k]))
  const groups: FileGroup[] = []
  for (const file of answer.catalog.files) {
    let group = groups.find((g) => g.owner === file.owner)
    if (!group) groups.push((group = { owner: file.owner, files: [] }))
    group.files.push({ file, kind: kinds.get(file.kind) })
  }
  return groups
}
