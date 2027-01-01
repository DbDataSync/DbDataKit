import { useState } from 'react'
import { useParams } from 'react-router-dom'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ErrorBanner, Link, useIsAdmin, useNavigate } from '@dbdatakit/shell'
import { projectKey, workspaceApi } from '../api'
import { abandonState } from '../model'
import { draftPath } from '../designers'
import { WorkspaceShell } from '../WorkspaceShell'
import { ChangesPanel, HistoryPanel } from './WorkspacePage'

/**
 * One draft across its workspace's projects, at `/:workspace/:draft` (`DbDataWorkspace/README.md`, "Workspaces and projects"): the projects it holds, each opening its own page, the changes
 * of all of them listed under the project each file is in, one commit and one merge that take them together, and the draft's history.
 */
export function DraftPage() {
  const { workspace = '', id = '' } = useParams()
  const client = useQueryClient()
  const navigate = useNavigate()
  const canWrite = useIsAdmin()
  const [tab, setTab] = useState<'changes' | 'history'>('changes')
  const [asking, setAsking] = useState(false)
  const [merged, setMerged] = useState<{ sha: string | null } | null>(null)
  const drafts = useQuery({ queryKey: ['workspace', 'list', workspace], queryFn: () => workspaceApi.workspaces(workspace) })
  const hosted = useQuery({ queryKey: ['workspace', 'projects'], queryFn: () => workspaceApi.projects() })
  const projects = (hosted.data ?? []).filter((p) => (p.workspace ?? p.id) === workspace)
  const draft = drafts.data?.find((w) => w.id === id)
  const abandon = useMutation({
    mutationFn: () => workspaceApi.abandon(workspace, id),
    onSuccess: async () => { await client.invalidateQueries({ queryKey: ['workspace'] }); navigate('/') },
  })
  const editable = draft?.mine ?? false
  const can = abandonState({ mine: editable, canWrite })
  const crumbs = [{ label: 'Workspaces', to: '/' }, { label: workspace, mono: true }, { label: draft?.name ?? id, mono: true, heading: true }]

  if (merged) {
    return (
      <WorkspaceShell crumbs={crumbs}>
        <div className="pane" data-testid="wsd-merged">
          <div className="empty">Merged into {workspace}{merged.sha ? ` as ${merged.sha.slice(0, 8)}` : ''}, every project at once. The draft is finished and its folder is gone. <Link to="/" data-testid="wsd-back">Back to the workspaces</Link></div>
        </div>
      </WorkspaceShell>
    )
  }
  return (
    <WorkspaceShell crumbs={crumbs}>
      <div className="pane" data-testid="wsd-page" data-workspace={workspace} data-draft={id}>
        <ErrorBanner error={drafts.error ?? hosted.error} />
        {drafts.data && !draft && <div className="empty" data-testid="wsd-missing">There is no draft {id} in {workspace}. <Link to="/">Back to the workspaces</Link></div>}
        {draft && (
          <>
            <div className="page-head">
              <h1 className="page-title mono" data-testid="wsd-title">{draft.name}</h1>
              <div className="row" style={{ gap: 10, alignItems: 'center', flexWrap: 'wrap' }}>
                <span className="hint" data-testid="wsd-owner">{draft.owner}{draft.mine ? ' (you)' : ''}, branch <span className="mono">{draft.branch}</span></span>
                {!asking && <button type="button" className="btn" disabled={!can.enabled} title={can.why ?? undefined} data-testid="wsd-abandon" onClick={() => setAsking(true)}>Abandon</button>}
                {asking && (
                  <>
                    <span className="hint">Whatever was committed here and not merged is lost, in every project.</span>
                    <button type="button" className="btn btn-danger" disabled={abandon.isPending} data-testid="wsd-abandon-confirm" onClick={() => abandon.mutate()}>Abandon it</button>
                    <button type="button" className="btn" data-testid="wsd-abandon-cancel" onClick={() => setAsking(false)}>Keep it</button>
                  </>
                )}
              </div>
            </div>
            <ErrorBanner error={abandon.error} />
            {!editable && <div className="hint" data-testid="wsd-readonly">This is {draft.owner}'s draft: you can read it, and only they edit and commit it.</div>}
            <div className="card" data-testid="wsd-projects">
              <div className="card-body">
                <div className="card-title">The projects of {workspace}</div>
                {hosted.data && projects.length === 0 && <div className="empty" data-testid="wsd-projects-none">The workspace lists no project.</div>}
                {projects.length > 0 && (
                  <table className="table">
                    <thead><tr><th>Project</th><th>Kind</th><th>Folder</th><th /></tr></thead>
                    <tbody>
                      {projects.map((p) => (
                        <tr key={p.id} data-testid="wsd-project" data-project={p.id}>
                          <td className="mono">{p.title ?? p.id}</td>
                          <td>{p.kind}</td>
                          <td className="mono">{p.path ?? '.'}</td>
                          <td><Link to={draftPath(projectKey(p), id)} className="btn" data-testid={`wsd-open-${p.id}`}>Open</Link></td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                )}
                <div className="hint">Edit each project's files on its page. One commit here takes the edits of every project, and one merge takes them into {workspace} together.</div>
              </div>
            </div>
            <div className="subtabbar" style={{ margin: '18px 0 8px' }} role="tablist">
              <button type="button" role="tab" aria-selected={tab === 'changes'} className={`subtab ${tab === 'changes' ? 'active' : ''}`} data-testid="wsd-tab-changes" onClick={() => setTab('changes')}>Changes</button>
              <button type="button" role="tab" aria-selected={tab === 'history'} className={`subtab ${tab === 'history' ? 'active' : ''}`} data-testid="wsd-tab-history" onClick={() => setTab('history')}>History</button>
            </div>
            {tab === 'changes'
              ? <ChangesPanel project={workspace} id={id} editable={editable} canWrite={canWrite} projects={projects.map((p) => ({ id: p.id, path: p.path }))}
                  onMerged={(sha) => { setMerged({ sha }); void client.invalidateQueries({ queryKey: ['workspace'] }) }} />
              : <HistoryPanel project={workspace} id={id} />}
          </>
        )}
      </div>
    </WorkspaceShell>
  )
}
