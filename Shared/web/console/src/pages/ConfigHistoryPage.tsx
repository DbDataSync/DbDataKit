import { useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ErrorBanner } from '@dbdatakit/shell'
import { ConsoleShell } from '../ConsoleShell'
import { changeWord, commitAuthor, configHistoryApi, copyState, instancesState, shortSha, type KeepSide, type ConfigCommit, type ConfigCommitDiff, type ServerConfigCopy, type UncommittedFile } from '../configHistory'

const when = (iso: string) => new Date(iso).toLocaleString()

export interface ConfigHistoryViewProps {
  commits: ConfigCommit[]
  uncommitted: UncommittedFile[]
  servers: ServerConfigCopy[]
  open: string | null
  diff: ConfigCommitDiff | null
  path: string
  note: string
  busy: boolean
  error: unknown
  onPath: (path: string) => void
  onNote: (note: string) => void
  onOpen: (sha: string | null) => void
  onCommitUncommitted: () => void
  onUndo: (sha: string) => void
  onSend: (server: string) => void
  onResolve: (server: string, keep: KeepSide) => void
  /** Gives this server the configuration folder of a lost server it replaces; left out, the row offers no replacement. */
  onReplace?: (server: string, from: string) => void
}

/** The page without its data fetching, so it can be rendered and pressed in a test. */
/** Gives a server that replaces a lost one (forgotten first) the lost server's configuration folder: the instance id of the lost server, then Take over its configuration. */
function ReplaceLost({ busy, onReplace }: { busy: boolean; onReplace: (from: string) => void }) {
  const [from, setFrom] = useState('')
  return (
    <span className="row" style={{ gap: 4 }}>
      <input value={from} onChange={(e) => setFrom(e.target.value)} placeholder="Replaces (instance id)" maxLength={128} data-testid="config-server-replaces"
        title="The instance id of a lost server this one takes the place of; forget the lost server first." />
      <button type="button" className="btn btn-sm" disabled={busy || from.trim() === ''} onClick={() => onReplace(from.trim())} data-testid="config-server-replace">Take over its configuration</button>
    </span>
  )
}

export function ConfigHistoryView({ commits, uncommitted, servers, open, diff, path, note, busy, error, onPath, onNote, onOpen, onCommitUncommitted, onUndo, onSend, onResolve, onReplace }: ConfigHistoryViewProps) {
  const waiting = uncommitted.length > 0
  return (
    <div className="pane" data-testid="config-history">
      <div className="page-head">
        <h1 className="page-title">Configuration history</h1>
        <span className="page-note">Every change the console made to its connections, the agent policy, the bindings, the agents&apos; definitions and each server&apos;s configuration, with who made it. Undo a change here; the console writes the file back as it was.</span>
      </div>
      <ErrorBanner error={error} />
      {waiting && (
        <div className="card" style={{ marginBottom: 12 }} data-testid="config-uncommitted"><div className="card-body">
          <strong>Changed on the machine</strong>
          <div className="hint">These files were changed outside the console. Commit them to keep them in the history in your name; a change cannot be undone here until they are.</div>
          <ul>{uncommitted.map((f) => <li key={f.path} data-testid="config-uncommitted-file" data-kind={f.kind}><span className="mono">{f.path}</span> {changeWord(f.kind)}</li>)}</ul>
          <div className="row" style={{ gap: 8 }}>
            <input value={note} onChange={(e) => onNote(e.target.value)} placeholder="What was changed (optional)" maxLength={200} data-testid="config-uncommitted-note" />
            <button type="button" className="btn btn-sm btn-primary" disabled={busy} onClick={onCommitUncommitted} data-testid="config-uncommitted-commit">Commit these changes</button>
          </div>
        </div></div>
      )}
      {servers.length > 0 && (
        <div className="card" style={{ marginBottom: 12 }} data-testid="config-servers"><div className="card-body">
          <strong>Servers</strong>
          <div className="hint">Each Gateway and Runner runs from a copy of its configuration folder, its folder under servers/ in this repository. The console sends a server its folder after each change and every minute; a server that is behind runs from an earlier commit.</div>
          <table className="table"><tbody>
            {servers.map((s) => (
              <tr key={s.server} data-testid="config-server" data-server={s.server} data-behind={s.behind ? 'true' : 'false'}>
                <td>{s.name}</td>
                <td data-testid="config-server-state" title={s.problem ?? undefined}>{copyState(s)}</td>
                <td className="mono">{s.keepsCopy && (s.held ? `holds ${shortSha(s.held)}` : 'holds nothing yet')}{s.behind && s.expected ? ` of ${shortSha(s.expected)}` : ''}</td>
                <td>
                  {s.problem && <span className={s.block ? 'error' : 'hint'} data-testid="config-server-problem">{s.problem}</span>}
                  {instancesState(s) && <div className="hint" data-testid="config-server-instances">{instancesState(s)}</div>}
                  {(s.instances ?? []).filter((i) => i.problem).map((i) => <div key={i.name} className="error" data-testid="config-server-instance-problem">{i.problem}</div>)}
                </td>
                <td className="row" style={{ gap: 6 }}>
                  {s.keepsCopy && <button type="button" className="btn btn-sm" onClick={() => onPath(s.folder)} data-testid="config-server-history">History</button>}
                  {s.keepsCopy && <button type="button" className="btn btn-sm" disabled={busy} onClick={() => onSend(s.server)} data-testid="config-server-send">Send now</button>}
                  {s.block?.kind === 'conflict' && <button type="button" className="btn btn-sm" disabled={busy} onClick={() => onResolve(s.server, 'server')} data-testid="config-server-keep-server">Keep the server's version</button>}
                  {(s.block || (s.instances ?? []).some((i) => i.problem)) && <button type="button" className="btn btn-sm" disabled={busy} onClick={() => onResolve(s.server, 'console')} data-testid="config-server-keep-console">Keep the console's version</button>}
                  {s.keepsCopy && onReplace && <ReplaceLost busy={busy} onReplace={(from) => onReplace(s.server, from)} />}
                </td>
              </tr>
            ))}
          </tbody></table>
        </div></div>
      )}
      <div className="row" style={{ gap: 12, marginBottom: 12 }}>
        <label>File or folder <input value={path} onChange={(e) => onPath(e.target.value)} placeholder="connections/crm.yml" data-testid="config-path" /></label>
      </div>
      {commits.length === 0 && <div className="empty" data-testid="config-none">{path ? 'No change touched this path.' : 'Nothing has been committed yet.'}</div>}
      {commits.map((c) => (
        <div key={c.sha} className="card" style={{ marginBottom: 8 }} data-testid="config-commit" data-sha={c.sha} data-author={c.authorId}><div className="card-body">
          <button type="button" className="link" onClick={() => onOpen(open === c.sha ? null : c.sha)} data-testid="config-commit-toggle">{c.message}</button>
          <div className="hint"><span data-testid="config-commit-author">{commitAuthor(c)}</span> · <span title={c.at}>{when(c.at)}</span> · <span className="mono">{shortSha(c.sha)}</span></div>
          {open === c.sha && diff?.sha === c.sha && (
            <div data-testid="config-commit-diff">
              {diff.changes.map((f) => (
                <div key={f.path} style={{ margin: '6px 0' }} data-testid="config-diff-file" data-kind={f.kind}>
                  <span className="mono">{f.path}</span> {changeWord(f.kind)}
                  <div className="row" style={{ gap: 8, alignItems: 'flex-start' }}>
                    {f.before !== null && <pre className="mono" style={{ flex: 1, whiteSpace: 'pre-wrap' }} data-testid="config-diff-before">{f.before}</pre>}
                    {f.after !== null && <pre className="mono" style={{ flex: 1, whiteSpace: 'pre-wrap' }} data-testid="config-diff-after">{f.after}</pre>}
                  </div>
                </div>
              ))}
              {diff.truncated && <div className="hint">Some files are too large to show.</div>}
              <button type="button" className="btn btn-sm" disabled={busy || waiting} onClick={() => onUndo(c.sha)} data-testid="config-commit-undo"
                title={waiting ? 'Commit the changes made on the machine first.' : undefined}>Undo this change</button>
            </div>
          )}
        </div></div>
      ))}
    </div>
  )
}

/** The history of the console's configuration files (administrators): its commits newest first, the changes made on the machine, undoing a commit, and where each server stands with its configuration folder. `?path=` opens the history of one path. */
export function ConfigHistoryPage() {
  const client = useQueryClient()
  const [search] = useSearchParams()
  const [path, setPath] = useState(search.get('path') ?? '')
  const [note, setNote] = useState('')
  const [open, setOpen] = useState<string | null>(null)
  const refresh = () => client.invalidateQueries({ queryKey: ['config'] })
  const history = useQuery({ queryKey: ['config', 'history', path], queryFn: () => configHistoryApi.history(path.trim() || undefined) })
  const uncommitted = useQuery({ queryKey: ['config', 'uncommitted'], queryFn: configHistoryApi.uncommitted })
  const servers = useQuery({ queryKey: ['config', 'servers'], queryFn: configHistoryApi.servers, refetchInterval: 30_000 })
  const diff = useQuery({ queryKey: ['config', 'commit', open], queryFn: () => configHistoryApi.commit(open!), enabled: open !== null })
  const commit = useMutation({ mutationFn: () => configHistoryApi.commitUncommitted(note), onSuccess: () => { setNote(''); refresh() } })
  const send = useMutation({ mutationFn: (server: string) => configHistoryApi.send(server), onSuccess: refresh })
  const resolve = useMutation({ mutationFn: ({ server, keep }: { server: string; keep: KeepSide }) => configHistoryApi.resolve(server, keep), onSuccess: refresh })
  const replace = useMutation({ mutationFn: ({ server, from }: { server: string; from: string }) => configHistoryApi.replace(server, from), onSuccess: refresh })
  const undo = useMutation({ mutationFn: (sha: string) => configHistoryApi.revert(sha), onSuccess: () => { setOpen(null); refresh() } })
  return (
    <ConsoleShell crumbs={[{ label: 'Configuration history', heading: true }]}>
      <ConfigHistoryView commits={history.data ?? []} uncommitted={uncommitted.data ?? []} servers={servers.data ?? []} open={open} diff={diff.data ?? null} path={path} note={note}
        busy={commit.isPending || undo.isPending || send.isPending || resolve.isPending || replace.isPending} error={history.error ?? uncommitted.error ?? servers.error ?? diff.error ?? commit.error ?? undo.error ?? send.error ?? resolve.error ?? replace.error}
        onPath={setPath} onNote={setNote} onOpen={setOpen} onCommitUncommitted={() => commit.mutate()} onUndo={(sha) => undo.mutate(sha)} onSend={(server) => send.mutate(server)}
        onResolve={(server, keep) => resolve.mutate({ server, keep })} onReplace={(server, from) => replace.mutate({ server, from })} />
    </ConsoleShell>
  )
}
