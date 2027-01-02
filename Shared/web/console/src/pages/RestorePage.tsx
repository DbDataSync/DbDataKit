import { Fragment, useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Link, useParams } from 'react-router-dom'
import { ErrorBanner, TabLinks, type SubTab } from '@dbdatakit/shell'
import { ConsoleShell } from '../ConsoleShell'
import { BackupSetCard } from './BackupSetCard'
import {
  addressOf, backupOf, codeSpans, commitLine, configRollup, fileGroups, findings, hostReportSections, keyRows, recoveryApi, serverOfAddress, when,
  type RecoveryAnswer, type RecoveryConfig, type RecoveryServer,
} from '../recovery'

export type RestoreArea = 'overview' | 'bootstrap' | 'configuration' | 'keys' | 'state' | 'files'

const TABS: SubTab[] = [
  { label: 'Overview', path: null, testId: 'restore-tab-overview' },
  { label: 'Bootstrap', path: 'bootstrap', testId: 'restore-tab-bootstrap' },
  { label: 'Configuration', path: 'configuration', testId: 'restore-tab-configuration' },
  { label: 'Keys and certificates', path: 'keys', testId: 'restore-tab-keys' },
  { label: 'State', path: 'state', testId: 'restore-tab-state' },
  { label: 'Files', path: 'files', testId: 'restore-tab-files' },
]

const NOTES: Record<RestoreArea, string> = {
  overview: 'Every server, what each depends on to be restored, and what needs a look first.',
  bootstrap: 'What each server reads before it reaches its state: its folders, its settings file, its address, and the host\'s report of the machine.',
  configuration: 'The configuration each server keeps, one line per kind. Open a kind to see the files on each server, or a server to see all of its own.',
  keys: 'Each key and certificate, what is lost with it, how it rotates, and when it ends or was last rotated.',
  state: 'Where each server keeps its state, and its last backup.',
  files: 'Every file and folder a service, the signer and the host keep, and how each is backed up.',
}

/** The commit a central kind's files are on a server, marked when its copy is behind or held back. */
function Commit({ server, config }: { server: RecoveryServer; config: RecoveryConfig }) {
  const { text, behind } = commitLine(server, config)
  return <div className={behind ? 'hint warn' : 'hint'} data-testid="restore-commit" data-behind={behind}><span className="mono">{text}</span></div>
}

/** A card of one server or one kind: the page's small text, with room around it. */
const CARD = { marginBottom: 16, padding: '10px 14px', fontSize: 12, lineHeight: 1.5 } as const

/** A line of text with `code` spans drawn as code. */
function Line({ text }: { text: string }) {
  return <>{codeSpans(text).map((p, i) => (p.code ? <code key={i}>{p.text}</code> : <Fragment key={i}>{p.text}</Fragment>))}</>
}

/** A definition's text: its first line, then each line starting `- ` as an item of a list. */
function Prose({ text }: { text: string }) {
  const lines = text.split('\n')
  const items = lines.filter((l) => l.startsWith('- '))
  const lead = lines.filter((l) => !l.startsWith('- '))
  return (
    <>
      {lead.map((l, i) => <Line key={i} text={l} />)}
      {items.length > 0 && <ul style={{ margin: '2px 0 0', paddingLeft: 16 }}>{items.map((l, i) => <li key={i}><Line text={l.slice(2)} /></li>)}</ul>}
    </>
  )
}

/** A server's name, product and whether the report shown is now or the last one it gave. */
function ServerName({ server }: { server: RecoveryServer }) {
  const dot = server.reachable && !server.problem ? 'dot-ok' : server.stale ? 'dot-warn' : 'dot-bad'
  return (
    <span className="row" style={{ gap: 6, alignItems: 'center' }} data-testid="restore-server-name">
      <span className={`dot ${dot}`} aria-hidden />
      <span className="name">{server.name}</span>
      {server.stale && <span className="badge" data-testid="restore-stale" title={`It does not answer now; shown as it reported on ${when(server.report?.reported_at)}.`}>last report</span>}
      {!server.reachable && !server.stale && <span className="badge" data-testid="restore-unreachable">unreachable</span>}
    </span>
  )
}

function Overview({ answer }: { answer: RecoveryAnswer }) {
  const now = new Date(answer.checked_at)
  const columns = '1.4fr 1fr 1fr 1.2fr 3fr'
  return (
    <div className="card flush" role="table" aria-label="Servers" data-testid="restore-servers">
      <div className="grid-head" role="row" style={{ gridTemplateColumns: columns, gap: 14 }}><span>Server</span><span>Product</span><span>Version</span><span>Reported</span><span>Needs a look</span></div>
      {answer.servers.map((server) => {
        const found = findings(server, now)
        return (
          <div key={addressOf(server)} role="row" className="grid-row auto" style={{ gridTemplateColumns: columns, gap: 14 }} data-testid="restore-server" data-server={addressOf(server)} data-reachable={server.reachable}>
            <ServerName server={server} />
            <span>{server.report?.product ?? server.product ?? '–'}</span>
            <span className="mono">{server.report?.version ?? '–'}</span>
            <span>{when(server.report?.reported_at)}</span>
            <span className="wrap" data-testid="restore-findings">
              {found.length === 0 ? <span className="dim">Nothing.</span> : <ul style={{ margin: 0, paddingLeft: 16 }}>{found.map((f) => <li key={f}>{f}</li>)}</ul>}
            </span>
          </div>
        )
      })}
    </div>
  )
}

function Bootstrap({ answer }: { answer: RecoveryAnswer }) {
  return (
    <>
      {answer.servers.map((server) => {
        const report = server.report
        const host = report?.host ? { ...report.host, services: report.host.services.filter((s) => s.service === report.service || report.host!.services.length === 1) } : null
        return (
          <div key={addressOf(server)} className="card" style={CARD} data-testid="restore-bootstrap" data-server={addressOf(server)}>
            <div className="card-title"><ServerName server={server} /></div>
            {!report && <div className="empty">{server.problem ?? 'No report.'}</div>}
            {report && (
              <table className="kv" data-testid="restore-bootstrap-items" style={{ width: '100%', borderCollapse: 'collapse' }}>
                <tbody>
                  {report.bootstrap.map((item) => (
                    <tr key={item.name} data-testid="restore-bootstrap-item" data-name={item.name}>
                      <th style={{ textAlign: 'left', fontWeight: 500, width: '22%', verticalAlign: 'top', padding: '3px 8px 3px 0' }}>{item.name}</th>
                      <td className="mono" style={{ padding: '3px 8px 3px 0', wordBreak: 'break-all' }}>{item.value ?? '(none)'}</td>
                      <td className="hint" style={{ padding: '3px 0' }}>{item.note ?? ''}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
            {report && host && (
              <div data-testid="restore-host-report" style={{ marginTop: 12 }}>
                <div className="card-title sm">The host's report of the machine and the {report.service}</div>
                {hostReportSections(host).map((section) => (
                  <div key={section.heading} data-testid="restore-host-section" data-heading={section.heading}>
                    <div className="mono" style={{ fontWeight: 600, marginTop: 6, fontSize: 12 }}>{section.heading}</div>
                    {section.lines.map(([k, v]) => (
                      <div key={k} className="row mono" style={{ gap: 8, fontSize: 12 }}><span style={{ minWidth: 190, color: 'var(--ink-7)' }}>{k}</span><span style={{ wordBreak: 'break-all' }}>{v}</span></div>
                    ))}
                  </div>
                ))}
              </div>
            )}
            {report && !host && <div className="hint" data-testid="restore-no-host">{report.host_problem ?? 'Not under the host service: there is no machine report.'}</div>}
          </div>
        )
      })}
    </>
  )
}

function Paths({ paths }: { paths: { path: string; machine_path: string | null }[] }) {
  return (
    <ul style={{ margin: 0, paddingLeft: 16 }}>
      {paths.map((p) => (
        <li key={p.path} data-testid="restore-path">
          <span className="mono">{p.machine_path ?? p.path}</span>
          {p.machine_path && p.machine_path !== p.path && <span className="hint"> (in the container: <span className="mono">{p.path}</span>)</span>}
        </li>
      ))}
    </ul>
  )
}

function Configuration({ answer }: { answer: RecoveryAnswer }) {
  const [open, setOpen] = useState<string[]>([])
  const rollup = configRollup(answer)
  const toggle = (id: string) => setOpen((o) => (o.includes(id) ? o.filter((x) => x !== id) : [...o, id]))
  return (
    <>
      <div className="card flush" role="table" aria-label="Configuration" data-testid="restore-config">
        {rollup.map(({ kind, entries }) => {
          const expanded = open.includes(kind.id)
          return (
            <div key={kind.id} data-testid="restore-config-kind" data-kind={kind.id} data-expanded={expanded}>
              <button type="button" role="row" className={`grid-row auto ${expanded ? 'active' : ''}`} style={{ gridTemplateColumns: '1.6fr 0.6fr 3fr 1fr', gap: 14, textAlign: 'left' }} aria-expanded={expanded} onClick={() => toggle(kind.id)} data-testid="restore-config-toggle">
                <span className="name">{expanded ? '▾' : '▸'} {kind.title}</span>
                <span>{kind.central && <span className="badge badge-accent" data-testid="restore-central" title="Kept in the console's configuration repository; each server holds a copy.">central</span>}</span>
                <span className="wrap"><Prose text={kind.holds} /></span>
                <span>{entries.length === 1 ? entries[0].server.name : `${entries.length} servers`}</span>
              </button>
              {expanded && (
                <div style={{ padding: '6px 14px 12px 28px', fontSize: 12 }} data-testid="restore-config-entries">
                  <div className="hint" style={{ marginBottom: 6 }}>Backed up by: <Prose text={kind.backed_up_by} /></div>
                  {entries.map(({ server, config }) => (
                    <div key={`${addressOf(server)}-${config.name}`} className="row" style={{ gap: 14, alignItems: 'flex-start', marginBottom: 6 }} data-testid="restore-config-entry" data-server={addressOf(server)}>
                      <Link to={`/restore/configuration/${addressOf(server)}`} style={{ minWidth: 160 }} data-testid="restore-config-server">{server.name}</Link>
                      <div style={{ flex: 1 }}>
                        <Paths paths={config.paths} />
                        {kind.central && <Commit server={server} config={config} />}
                        {config.note && <div className="hint">{config.note}</div>}
                      </div>
                    </div>
                  ))}
                </div>
              )}
            </div>
          )
        })}
      </div>
      {rollup.length === 0 && <div className="empty">No server reported its configuration.</div>}
    </>
  )
}

function ServerConfiguration({ answer, server }: { answer: RecoveryAnswer; server: RecoveryServer }) {
  const kinds = new Map(answer.catalog.configuration.map((k) => [k.id, k]))
  const configs = configRollup({ ...answer, servers: [server] }).flatMap((r) => r.entries.map((e) => ({ kind: r.kind, config: e.config })))
  return (
    <div className="card" style={CARD} data-testid="restore-config-detail" data-server={addressOf(server)}>
      <div className="card-title"><ServerName server={server} /></div>
      {server.report?.machine && <div className="hint">On the machine {server.report.machine}.</div>}
      {configs.length === 0 && <div className="empty">{server.problem ?? 'It reported no configuration.'}</div>}
      {configs.map(({ kind, config }) => (
        <div key={config.name} style={{ marginTop: 10 }} data-testid="restore-config-item" data-kind={config.kind}>
          <div className="row" style={{ gap: 8, alignItems: 'center' }}>
            <span className="name">{kinds.get(config.kind)?.title ?? config.kind}</span>
            {kind.central && <span className="badge badge-accent" data-testid="restore-central">central</span>}
          </div>
          <Paths paths={config.paths} />
          {kind.central && <Commit server={server} config={config} />}
          {config.note && <div className="hint">{config.note}</div>}
        </div>
      ))}
    </div>
  )
}

const expiryText = { never: 'does not expire', expired: 'expired', soon: 'renew soon', ok: '' } as const

function Keys({ answer }: { answer: RecoveryAnswer }) {
  const rows = keyRows(answer, new Date(answer.checked_at))
  const kinds = answer.catalog.keys.filter((k) => rows.some((r) => r.key.kind === k.id))
  const columns = '1.2fr 2fr 1.6fr 1fr 1.2fr'
  return (
    <>
      {kinds.map((kind) => (
        <div key={kind.id} className="card flush" style={{ marginBottom: 16 }} data-testid="restore-key-kind" data-kind={kind.id}>
          <div style={{ padding: '10px 14px', fontSize: 12, lineHeight: 1.5 }}>
            <div className="card-title">{kind.title}</div>
            <div className="hint"><strong>Protects: </strong><Prose text={kind.protects} /></div>
            <div style={{ marginTop: 6 }} data-testid="restore-key-lost"><strong>If it is lost: </strong><Prose text={kind.lost} /></div>
            <div style={{ marginTop: 4 }} data-testid="restore-key-rotation"><strong>Rotates: </strong>{kind.rotates ? <Prose text={kind.rotates} /> : 'no command rotates it.'}</div>
            {kind.expires && <div style={{ marginTop: 4 }} data-testid="restore-key-expiry"><strong>Expires: </strong><Prose text={kind.expires} /></div>}
            <div className="hint" style={{ marginTop: 4 }}><strong>Kept: </strong><Prose text={kind.kept} /></div>
          </div>
          <div className="grid-head" role="row" style={{ gridTemplateColumns: columns, gap: 14 }}><span>Server</span><span>Key</span><span>Protected by</span><span>Rotated</span><span>Expires</span></div>
          {rows.filter((r) => r.key.kind === kind.id).map((row) => (
            <div key={`${addressOf(row.server)}-${row.key.name}`} role="row" className="grid-row auto" style={{ gridTemplateColumns: columns, gap: 14 }} data-testid="restore-key" data-server={addressOf(row.server)} data-expiry={row.expiry}>
              <ServerName server={row.server} />
              <span className="wrap">
                <span>{row.key.name}</span>
                {(row.key.machine_path ?? row.key.where) && <div className="hint mono">{row.key.machine_path ?? row.key.where}</div>}
                {row.key.note && <div className="hint">{row.key.note}</div>}
              </span>
              <span className="wrap">{row.key.protection ?? '–'}{row.key.covered === false && <div className="hint warn">no backup covers it</div>}</span>
              <span data-testid="restore-key-rotated">{row.key.rotated ? when(row.key.rotated) : row.key.kind === 'host-master-key' ? 'never' : '–'}</span>
              <span data-testid="restore-key-expires">
                {row.key.expires ? when(row.key.expires) : expiryText.never}
                {row.key.expires && expiryText[row.expiry] && <div className="hint warn">{expiryText[row.expiry]}</div>}
              </span>
            </div>
          ))}
        </div>
      ))}
      {kinds.length === 0 && <div className="empty">No server reported its keys.</div>}
    </>
  )
}

const backupText = { none: 'no backup set', never: 'not run yet', failed: 'failed', old: 'late', ok: '' } as const

function State({ answer }: { answer: RecoveryAnswer }) {
  const now = new Date(answer.checked_at)
  const columns = '1.3fr 0.8fr 2.2fr 2.2fr 1.4fr 0.6fr'
  return (
    <div className="card flush" role="table" aria-label="State" data-testid="restore-state">
      <div className="grid-head" role="row" style={{ gridTemplateColumns: columns, gap: 14 }}><span>Server</span><span>Engine</span><span>Connection</span><span>Backup folder</span><span>Last backup</span><span /></div>
      {answer.servers.map((server) => {
        const state = server.report?.state ?? null
        const backup = backupOf(state, now)
        return (
          <div key={addressOf(server)} role="row" className="grid-row auto" style={{ gridTemplateColumns: columns, gap: 14 }} data-testid="restore-state-row" data-server={addressOf(server)} data-backup={backup}>
            <ServerName server={server} />
            <span>{state?.engine ?? '–'}</span>
            <span className="wrap">
              <span className="mono">{state?.connection ?? '–'}</span>
              {state?.from && <div className="hint">from {state.from}</div>}
              {state && state.modules.length > 0 && <div className="hint">modules: {state.modules.join(', ')}</div>}
            </span>
            <span className="wrap">
              <span className="mono">{state?.backup.machine_path ?? state?.backup.directory ?? '–'}</span>
              {state?.backup.directory && <div className="hint">every {state.backup.every_hours ?? 24} hours, {state.backup.keep ?? '–'} kept</div>}
            </span>
            <span>
              {when(state?.backup.last)}
              {state && backupText[backup] && <div className="hint warn">{backupText[backup]}</div>}
              {state?.problem && <div className="hint warn">{state.problem}</div>}
            </span>
            <Link className="btn" to={`/state/${addressOf(server)}`} data-testid="restore-state-open">Open</Link>
          </div>
        )
      })}
    </div>
  )
}

function Files({ answer }: { answer: RecoveryAnswer }) {
  const groups = fileGroups(answer)
  const columns = '0.8fr 1.4fr 0.9fr 2.6fr 1.6fr'
  return (
    <>
      <div className="card" style={CARD} data-testid="restore-backup-kinds">
        {answer.catalog.backup_kinds.map((k) => (
          <div key={k.id} data-testid="restore-backup-kind" data-kind={k.id}><strong>{k.title}: </strong><Line text={k.backed_up_by} /></div>
        ))}
      </div>
      {groups.map((group) => (
        <div key={group.owner} className="card flush" style={{ marginBottom: 16 }} role="table" aria-label={`The files of ${group.owner}`} data-testid="restore-files" data-owner={group.owner}>
          <div className="card-title" style={{ padding: '10px 14px 0' }}>{group.owner}</div>
          <div className="grid-head" role="row" style={{ gridTemplateColumns: columns, gap: 14 }}><span>Where</span><span>Path</span><span>Backed up as</span><span>What it holds</span><span>Why not</span></div>
          {group.files.map(({ file, kind }) => (
            <div key={`${file.place}-${file.path}`} role="row" className="grid-row auto" style={{ gridTemplateColumns: columns, gap: 14 }} data-testid="restore-file" data-kind={file.kind}>
              <span>{file.place}</span>
              <span className="mono wrap" data-testid="restore-file-path">{file.path || '(all of it)'}</span>
              <span>{kind?.title ?? file.kind}</span>
              <span className="wrap"><Line text={file.holds} /></span>
              <span className="wrap">{file.why && <Line text={file.why} />}</span>
            </div>
          ))}
        </div>
      ))}
      {groups.length === 0 && <div className="empty">The console sent no list of files.</div>}
    </>
  )
}

/**
 * The console's restore screens: for an administrator, every server and service, and each part restoring them needs, read from the report each
 * server gives (`GET /api/v1/recovery`) through the console. A server that does not answer is shown from its last report, marked so. Read only: each
 * row names where the thing is changed.
 *
 * Design: docs/configuration.md#the-consoles-restore-screens
 */
export function RestorePage({ area = 'overview' }: { area?: RestoreArea }) {
  const { server: serverAddress } = useParams()
  const answer = useQuery({ queryKey: ['recovery'], queryFn: recoveryApi.all, refetchInterval: 60_000, refetchOnMount: 'always' })
  const data = answer.data
  const detail = area === 'configuration' && serverAddress && data ? serverOfAddress(data, serverAddress) : undefined
  return (
    <ConsoleShell crumbs={[{ label: 'Restore', heading: true }]} tabs={<TabLinks base="/restore" tabs={TABS} />}>
      <div className="pane" data-testid="restore-page" data-area={area}>
        <div className="page-head">
          <h1 className="page-title">Restore</h1>
          <span className="page-note">{NOTES[area]}</span>
        </div>
        <ErrorBanner error={answer.error} />
        {answer.isLoading && <div className="hint" data-testid="restore-loading">Asking the servers…</div>}
        {data && area === 'overview' && <Overview answer={data} />}
        {data && area === 'bootstrap' && <Bootstrap answer={data} />}
        {data && area === 'configuration' && !serverAddress && <Configuration answer={data} />}
        {data && area === 'configuration' && serverAddress && (detail ? <ServerConfiguration answer={data} server={detail} /> : <div className="empty" data-testid="restore-no-server">No server is called {serverAddress}.</div>)}
        {data && area === 'keys' && <Keys answer={data} />}
        {area === 'state' && <BackupSetCard />}
        {data && area === 'state' && <State answer={data} />}
        {data && area === 'files' && <Files answer={data} />}
        {data && <div className="hint" style={{ marginTop: 12 }} data-testid="restore-checked">Asked at {when(data.checked_at)}.</div>}
      </div>
    </ConsoleShell>
  )
}
