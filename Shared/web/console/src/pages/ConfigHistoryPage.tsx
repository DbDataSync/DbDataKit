import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ErrorBanner } from '@dbdatakit/shell'
import { ConsoleShell } from '../ConsoleShell'
import { changeWord, commitAuthor, configHistoryApi, shortSha, type ConfigCommit, type ConfigCommitDiff, type UncommittedFile } from '../configHistory'

const when = (iso: string) => new Date(iso).toLocaleString()

export interface ConfigHistoryViewProps {
  commits: ConfigCommit[]
  uncommitted: UncommittedFile[]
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
}

/** The page without its data fetching, so it can be rendered and pressed in a test. */
export function ConfigHistoryView({ commits, uncommitted, open, diff, path, note, busy, error, onPath, onNote, onOpen, onCommitUncommitted, onUndo }: ConfigHistoryViewProps) {
  const waiting = uncommitted.length > 0
  return (
    <div className="pane" data-testid="config-history">
      <div className="page-head">
        <h1 className="page-title">Configuration history</h1>
        <span className="page-note">Every change the console made to its connections, the agent policy, the bindings and the agents&apos; definitions, with who made it. Undo a change here; the console writes the file back as it was.</span>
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

/** The history of the console's configuration files (administrators): its commits newest first, the changes made on the machine, and undoing a commit. */
export function ConfigHistoryPage() {
  const client = useQueryClient()
  const [path, setPath] = useState('')
  const [note, setNote] = useState('')
  const [open, setOpen] = useState<string | null>(null)
  const refresh = () => client.invalidateQueries({ queryKey: ['config'] })
  const history = useQuery({ queryKey: ['config', 'history', path], queryFn: () => configHistoryApi.history(path.trim() || undefined) })
  const uncommitted = useQuery({ queryKey: ['config', 'uncommitted'], queryFn: configHistoryApi.uncommitted })
  const diff = useQuery({ queryKey: ['config', 'commit', open], queryFn: () => configHistoryApi.commit(open!), enabled: open !== null })
  const commit = useMutation({ mutationFn: () => configHistoryApi.commitUncommitted(note), onSuccess: () => { setNote(''); refresh() } })
  const undo = useMutation({ mutationFn: (sha: string) => configHistoryApi.revert(sha), onSuccess: () => { setOpen(null); refresh() } })
  return (
    <ConsoleShell crumbs={[{ label: 'Configuration history', heading: true }]}>
      <ConfigHistoryView commits={history.data ?? []} uncommitted={uncommitted.data ?? []} open={open} diff={diff.data ?? null} path={path} note={note}
        busy={commit.isPending || undo.isPending} error={history.error ?? uncommitted.error ?? diff.error ?? commit.error ?? undo.error}
        onPath={setPath} onNote={setNote} onOpen={setOpen} onCommitUncommitted={() => commit.mutate()} onUndo={(sha) => undo.mutate(sha)} />
    </ConsoleShell>
  )
}
