import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ErrorBanner, Link, OutboundList, useIsAdmin } from '@dbdatakit/shell'
import { projectKey, workspaceApi, type ProjectSummary, type RemoteInput, type WorkspaceSummary } from '../api'
import { PROJECT_KIND } from '../projectKinds'
import { abandonState, createState, describeEvent, publishesTo, remoteLine, remoteProblem, removeProjectState, templatesOf, templateToSend, workspaceGroups, type WorkspaceGroup } from '../model'
import { WorkspaceShell } from '../WorkspaceShell'
import { openDraftPath } from '../designers'

const when = (iso: string) => (iso ? new Date(iso).toLocaleString() : '')

/** What happened to one draft, newest first. */
function History({ project, id }: { project: string; id: string }) {
  const events = useQuery({ queryKey: ['workspace', 'events', project, id], queryFn: () => workspaceApi.events(project, id) })
  return (
    <div className="hint" data-testid={`ws-history-${id}`}>
      <ErrorBanner error={events.error} />
      {events.isLoading && 'Loading...'}
      {(events.data ?? []).map((e, i) => <div key={i} data-testid="ws-event" data-kind={e.kind}>{describeEvent(e)} <span className="muted">({when(e.at)})</span></div>)}
    </div>
  )
}

/** One draft's row: its owner and branch, its history, and Abandon for its owner (asked twice, because what was not merged goes with it). */
function WorkspaceRow({ project, open, workspace, canWrite }: { project: string; open: string; workspace: WorkspaceSummary; canWrite: boolean }) {
  const client = useQueryClient()
  const [asking, setAsking] = useState(false)
  const [showHistory, setShowHistory] = useState(false)
  const abandon = useMutation({
    mutationFn: () => workspaceApi.abandon(project, workspace.id),
    onSuccess: async () => { setAsking(false); await client.invalidateQueries({ queryKey: ['workspace'] }) },
  })
  const can = abandonState({ mine: workspace.mine, canWrite })
  return (
    <tr data-testid="ws-workspace" data-workspace={workspace.id} data-project={project}>
      <td className="mono" data-testid="ws-name">{workspace.name}</td>
      <td data-testid="ws-owner">{workspace.owner}{workspace.mine ? ' (you)' : ''}</td>
      <td className="mono">{workspace.branch}</td>
      <td>{when(workspace.created)}</td>
      <td>
        <div className="row" style={{ gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>
          <Link to={open} className="btn btn-primary" data-testid={`ws-open-${workspace.id}`}>Open</Link>
          <button type="button" className="btn" data-testid={`ws-history-toggle-${workspace.id}`} onClick={() => setShowHistory((v) => !v)}>{showHistory ? 'Hide history' : 'History'}</button>
          {!asking && <button type="button" className="btn" disabled={!can.enabled} title={can.why ?? undefined} data-testid={`ws-abandon-${workspace.id}`} onClick={() => setAsking(true)}>Abandon</button>}
          {asking && (
            <>
              <span className="hint">Whatever was committed here and not merged is lost.</span>
              <button type="button" className="btn btn-danger" disabled={abandon.isPending} data-testid={`ws-abandon-confirm-${workspace.id}`} onClick={() => abandon.mutate()}>Abandon it</button>
              <button type="button" className="btn" data-testid={`ws-abandon-cancel-${workspace.id}`} onClick={() => setAsking(false)}>Keep it</button>
            </>
          )}
        </div>
        <ErrorBanner error={abandon.error} />
        {showHistory && <History project={project} id={workspace.id} />}
      </td>
    </tr>
  )
}

/** The fields of a git remote: its address, its branch (the remote's default when empty) and the vault reference of its login (none for a remote that needs none). */
function RemoteFields({ prefix, url, branch, credential, onChange }: { prefix: string; url: string; branch: string; credential: string; onChange: (field: 'url' | 'branch' | 'credential', value: string) => void }) {
  return (
    <>
      <input className="input mono" style={{ minWidth: 260 }} aria-label="Remote address" placeholder="https://github.com/acme/orders.git" value={url} onChange={(e) => onChange('url', e.target.value)} data-testid={`${prefix}-url`} />
      <input className="input mono" aria-label="Remote branch" placeholder="branch (the remote's default)" value={branch} onChange={(e) => onChange('branch', e.target.value)} data-testid={`${prefix}-branch`} />
      <input className="input mono" style={{ minWidth: 220 }} aria-label="Remote login" placeholder="vault:git/acme#token (optional)" value={credential} onChange={(e) => onChange('credential', e.target.value)} data-testid={`${prefix}-credential`} />
    </>
  )
}

const remoteToSend = (r: { url: string; branch: string; credential: string }): RemoteInput => ({ url: r.url.trim(), ...(r.branch.trim() ? { branch: r.branch.trim() } : {}), ...(r.credential.trim() ? { credential: r.credential.trim() } : {}) })

/**
 * The git remote a workspace follows (`project` is the workspace, or a project of it): where it stands (fetched when the card opens, at most every half minute), and, for an administrator, the form that gives the project a remote,
 * changes it or takes it away. A project given a remote is pushed to an empty one and moved forward to one that is ahead; one whose commits differ from the remote's is refused.
 */
export function ProjectRemoteSection({ project, canWrite }: { project: { id: string; workspace?: string; remote?: ProjectSummary['remote'] }; canWrite: boolean }) {
  const client = useQueryClient()
  const [editing, setEditing] = useState(false)
  const [form, setForm] = useState({ url: '', branch: '', credential: '' })
  const fetched = useQuery({ queryKey: ['workspace', 'remote', projectKey(project)], queryFn: () => workspaceApi.fetchRemote(projectKey(project)), enabled: !!project.remote, staleTime: 30_000 })
  const save = useMutation({
    mutationFn: (remote: RemoteInput | null) => workspaceApi.setRemote(projectKey(project), remote),
    onSuccess: async () => { setEditing(false); await client.invalidateQueries({ queryKey: ['workspace'] }) },
  })
  const remote = fetched.data ?? project.remote ?? null
  const line = remote ? remoteLine(remote) : null
  const problem = remoteProblem(form)
  return (
    <div style={{ margin: '4px 0 8px' }} data-testid={`ws-remote-${project.id}`}>
      {line && <div className={line.tone === 'ok' ? 'hint' : 'hint warn'} data-testid={`ws-remote-line-${project.id}`} data-tone={line.tone}>{line.text}</div>}
      {!remote && <div className="hint" data-testid={`ws-remote-none-${project.id}`}>This project lives only in this server and its drafts are merged here.</div>}
      <ErrorBanner error={fetched.error} />
      {canWrite && !editing && (
        <div className="row" style={{ gap: 8 }}>
          <button type="button" className="btn" data-testid={`ws-remote-edit-${project.id}`} onClick={() => { setForm({ url: '', branch: remote?.branch ?? '', credential: remote?.credential ?? '' }); setEditing(true) }}>{remote ? 'Change the git remote' : 'Give it a git remote'}</button>
          {remote && <button type="button" className="btn" disabled={save.isPending} data-testid={`ws-remote-remove-${project.id}`} onClick={() => save.mutate(null)}>Stop following the remote</button>}
        </div>
      )}
      {editing && (
        <form className="row" style={{ gap: 8, alignItems: 'center', flexWrap: 'wrap' }} data-testid={`ws-remote-form-${project.id}`} onSubmit={(e) => { e.preventDefault(); if (form.url.trim() && !problem) save.mutate(remoteToSend(form)) }}>
          <RemoteFields prefix={`ws-remote-${project.id}`} {...form} onChange={(field, value) => setForm((f) => ({ ...f, [field]: value }))} />
          <button type="submit" className="btn btn-primary" disabled={!form.url.trim() || !!problem || save.isPending} data-testid={`ws-remote-save-${project.id}`}>Follow this remote</button>
          <button type="button" className="btn" data-testid={`ws-remote-cancel-${project.id}`} onClick={() => setEditing(false)}>Cancel</button>
          {problem && <span className="hint" data-testid={`ws-remote-problem-${project.id}`}>{problem}</span>}
          <span className="hint">The address must be on the outbound list below. The project's commits are pushed to an empty remote; a remote that is ahead moves the project forward.</span>
        </form>
      )}
      {save.isSuccess && save.data.outcome && <div className="hint" data-testid={`ws-remote-outcome-${project.id}`}>{save.data.outcome === 'pushed' ? 'The project\'s commits were pushed to the remote.' : save.data.outcome === 'updated' ? 'The project moved forward to the remote\'s commits.' : 'The project and the remote were already the same.'}</div>}
      <ErrorBanner error={save.error} />
    </div>
  )
}

/** One project of a workspace, a row of its card: its name, kind and folder, and Remove for an administrator (asked twice: its folder leaves the workspace's branch). */
function ProjectRow({ workspace, project, canWrite, followsRemote }: { workspace: string; project: ProjectSummary; canWrite: boolean; followsRemote: boolean }) {
  const client = useQueryClient()
  const [asking, setAsking] = useState(false)
  const remove = useMutation({
    mutationFn: () => workspaceApi.removeProject(workspace, project.id),
    onSuccess: async () => { setAsking(false); await client.invalidateQueries({ queryKey: ['workspace'] }) },
  })
  const can = removeProjectState({ canWrite, atRoot: (project.path ?? '.') === '.', followsRemote, busy: remove.isPending })
  const key = `${workspace}-${project.id}`
  return (
    <tr data-testid="ws-project" data-project={project.id} data-workspace={workspace}>
      <td className="mono" data-testid="ws-project-title">{project.title ?? project.id}</td>
      <td>{project.kind}</td>
      <td className="mono" data-testid={`ws-project-place-${key}`}>{workspace}/{project.path ?? '.'}</td>
      <td>
        {canWrite && !asking && <button type="button" className="btn" disabled={!can.enabled} title={can.why ?? undefined} data-testid={`ws-project-remove-${key}`} onClick={() => setAsking(true)}>Remove</button>}
        {asking && (
          <div className="row" style={{ gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>
            <span className="hint">Its folder and its line in workspace.yaml are removed in a commit; the history keeps them.</span>
            <button type="button" className="btn btn-danger" disabled={remove.isPending} data-testid={`ws-project-remove-confirm-${key}`} onClick={() => remove.mutate()}>Remove it</button>
            <button type="button" className="btn" data-testid={`ws-project-remove-cancel-${key}`} onClick={() => setAsking(false)}>Keep it</button>
          </div>
        )}
        <ErrorBanner error={remove.error} />
      </td>
    </tr>
  )
}

/** The form on a workspace's card that adds a project to it: a name, a kind and a folder (the name when left empty). An administrator's; a workspace that follows a git remote gets its projects in a draft. */
function AddProject({ workspace, taken, canWrite, followsRemote }: { workspace: string; taken: readonly string[]; canWrite: boolean; followsRemote: boolean }) {
  const client = useQueryClient()
  const [id, setId] = useState('')
  const [kind, setKind] = useState<string>(PROJECT_KIND.app)
  const [folder, setFolder] = useState('')
  const kinds = useQuery({ queryKey: ['workspace', 'kinds'], queryFn: workspaceApi.projectKinds, staleTime: 60_000 })
  const add = useMutation({
    mutationFn: () => workspaceApi.createProject(id, null, kind, undefined, undefined, workspace, folder.trim() || undefined),
    onSuccess: async () => { setId(''); setFolder(''); await client.invalidateQueries({ queryKey: ['workspace'] }) },
  })
  const state = createState({ name: id, canWrite, busy: add.isPending, what: 'project', taken })
  if (!canWrite || followsRemote) return null
  return (
    <form className="row" style={{ gap: 8, alignItems: 'center', margin: '6px 0 10px', flexWrap: 'wrap' }} data-testid={`ws-add-project-${workspace}`} onSubmit={(e) => { e.preventDefault(); if (state.enabled) add.mutate() }}>
      <input className="input mono" aria-label={`New project in ${workspace}`} placeholder="project" value={id} onChange={(e) => setId(e.target.value)} data-testid={`ws-add-project-id-${workspace}`} />
      {(kinds.data?.length ?? 0) > 1 && (
        <select className="input" aria-label="Kind of project" value={kind} onChange={(e) => setKind(e.target.value)} data-testid={`ws-add-project-kind-${workspace}`}>
          {kinds.data!.map((k) => <option key={k.name} value={k.name}>{k.title}</option>)}
        </select>
      )}
      <input className="input mono" aria-label="Folder in the workspace" placeholder={`folder (${id.trim() || 'the project name'})`} value={folder} onChange={(e) => setFolder(e.target.value)} data-testid={`ws-add-project-path-${workspace}`} />
      <button type="submit" className="btn" disabled={!state.enabled} data-testid={`ws-add-project-go-${workspace}`}>Add project</button>
      {state.why && <span className="hint" data-testid={`ws-add-project-why-${workspace}`}>{state.why}</span>}
      <ErrorBanner error={add.error} />
    </form>
  )
}

/**
 * A workspace: its git remote, its projects (the editor of its `workspace.yaml`: listed, added, removed), its drafts and the form that makes one. A draft opens on the page of the
 * workspace's one project, or, with several, on its page across them.
 */
function WorkspaceCard({ group, canWrite }: { group: WorkspaceGroup; canWrite: boolean }) {
  const client = useQueryClient()
  const [name, setName] = useState('')
  const { workspace, projects } = group
  const drafts = useQuery({ queryKey: ['workspace', 'list', workspace.id], queryFn: () => workspaceApi.workspaces(workspace.id) })
  const create = useMutation({
    mutationFn: () => workspaceApi.createWorkspace(workspace.id, name),
    onSuccess: async () => { setName(''); await client.invalidateQueries({ queryKey: ['workspace'] }) },
  })
  const state = createState({ name, canWrite, busy: create.isPending, what: 'workspace', taken: (drafts.data ?? []).filter((w) => w.mine).map((w) => w.name) })
  const followsRemote = !!workspace.remote
  return (
    <div className="card" data-testid="ws-card" data-workspace={workspace.id}>
      <div className="card-body">
        <div className="card-title mono" data-testid="ws-card-title">{workspace.title ?? workspace.id}</div>
        {workspace.problem && <div className="hint warn" data-testid={`ws-problem-${workspace.id}`}>{workspace.problem}</div>}
        <ProjectRemoteSection project={{ id: workspace.id, remote: workspace.remote ?? null }} canWrite={canWrite} />
        <div className="hint" style={{ margin: '4px 0' }}>Projects</div>
        {projects.length === 0 && !workspace.problem && <div className="empty" data-testid={`ws-projects-none-${workspace.id}`}>This workspace lists no project.</div>}
        {projects.length > 0 && (
          <table className="table" data-testid={`ws-projects-${workspace.id}`}>
            <thead><tr><th>Project</th><th>Kind</th><th>Folder</th><th /></tr></thead>
            <tbody>{projects.map((p) => <ProjectRow key={p.id} workspace={workspace.id} project={p} canWrite={canWrite} followsRemote={followsRemote} />)}</tbody>
          </table>
        )}
        <AddProject workspace={workspace.id} taken={workspace.projects} canWrite={canWrite} followsRemote={followsRemote} />
        <div className="hint" style={{ margin: '10px 0 4px' }}>Drafts</div>
        <ErrorBanner error={drafts.error} />
        {drafts.data?.length === 0 && <div className="empty" data-testid={`ws-empty-${workspace.id}`}>No one has a draft of this workspace yet.</div>}
        {(drafts.data?.length ?? 0) > 0 && (
          <table className="table" data-testid={`ws-table-${workspace.id}`}>
            <thead><tr><th>Name</th><th>Owner</th><th>Branch</th><th>Made</th><th /></tr></thead>
            <tbody>{(drafts.data ?? []).map((w) => <WorkspaceRow key={w.id} project={workspace.id} open={openDraftPath(workspace.id, projects, w.id)} workspace={w} canWrite={canWrite} />)}</tbody>
          </table>
        )}
        <form className="row" style={{ gap: 8, alignItems: 'center', marginTop: 10, flexWrap: 'wrap' }} onSubmit={(e) => { e.preventDefault(); if (state.enabled) create.mutate() }}>
          <input className="input mono" aria-label={`New draft of ${workspace.id}`} placeholder="new-draft" value={name} onChange={(e) => setName(e.target.value)} data-testid={`ws-new-name-${workspace.id}`} />
          <button type="submit" className="btn btn-primary" disabled={!state.enabled} data-testid={`ws-new-create-${workspace.id}`}>New draft</button>
          {state.why && <span className="hint" data-testid={`ws-new-why-${workspace.id}`}>{state.why}</span>}
        </form>
        <ErrorBanner error={create.error} />
      </div>
    </div>
  )
}

/** The form that makes a project (an administrator's). */
function NewProject({ canWrite }: { canWrite: boolean }) {
  const client = useQueryClient()
  const [open, setOpen] = useState(false)
  const [id, setId] = useState('')
  const [title, setTitle] = useState('')
  const [kind, setKind] = useState<string>(PROJECT_KIND.app)
  const [template, setTemplate] = useState('')
  const [fromRemote, setFromRemote] = useState(false)
  const [workspace, setWorkspace] = useState('')
  const [folder, setFolder] = useState('')
  const [remote, setRemote] = useState({ url: '', branch: '', credential: '' })
  const projects = useQuery({ queryKey: ['workspace', 'projects'], queryFn: workspaceApi.projects })
  const kinds = useQuery({ queryKey: ['workspace', 'kinds'], queryFn: workspaceApi.projectKinds, staleTime: 60_000 })
  const chosen = kinds.data?.find((k) => k.name === kind)
  const create = useMutation({
    mutationFn: () => fromRemote
      ? workspaceApi.createProject(id, title.trim() || null, kind, undefined, remoteToSend(remote))
      : workspaceApi.createProject(id, title.trim() || null, kind, templateToSend(kinds.data, kind, template), undefined, workspace.trim() || undefined, (workspace.trim() && folder.trim()) || undefined),
    onSuccess: async () => { setId(''); setTitle(''); setWorkspace(''); setFolder(''); setRemote({ url: '', branch: '', credential: '' }); setFromRemote(false); setOpen(false); await client.invalidateQueries({ queryKey: ['workspace'] }) },
  })
  // a project's name is unique in its workspace only: with a workspace named, its projects' names are taken; with none, the new project makes a workspace of its name
  const taken = workspace.trim() && !fromRemote ? (projects.data ?? []).filter((p) => (p.workspace ?? p.id) === workspace.trim()).map((p) => p.id) : (projects.data ?? []).map((p) => p.workspace ?? p.id)
  const named = createState({ name: id, canWrite, busy: create.isPending, what: 'project', taken })
  const problem = fromRemote ? remoteProblem(remote) ?? (remote.url.trim() === '' ? 'Give the address of the git remote to clone.' : null) : null
  const state = { enabled: named.enabled && !problem, why: named.why ?? (id.trim() ? problem : null) }
  if (!canWrite) return <span className="hint" data-testid="ws-new-project-why">Making a project needs the administrator role.</span>
  if (!open) return <button type="button" className="btn btn-primary" data-testid="ws-new-project-open" onClick={() => setOpen(true)}>New project</button>
  return (
    <form className="row" style={{ gap: 8, alignItems: 'center', flexWrap: 'wrap' }} data-testid="ws-new-project-form" onSubmit={(e) => { e.preventDefault(); if (state.enabled) create.mutate() }}>
      <input className="input mono" aria-label="Project id" placeholder="project-id" value={id} onChange={(e) => setId(e.target.value)} data-testid="ws-new-project-id" />
 {(kinds.data?.length ?? 0) > 1 && (
        <select className="input" aria-label="Kind of project" value={kind} onChange={(e) => { setKind(e.target.value); setTemplate('') }} data-testid="ws-new-project-kind">
          {kinds.data!.map((k) => <option key={k.name} value={k.name}>{k.title}</option>)}
        </select>
      )}
      <label className="hint" style={{ display: 'flex', gap: 4, alignItems: 'center' }}><input type="checkbox" checked={fromRemote} onChange={(e) => setFromRemote(e.target.checked)} data-testid="ws-new-project-from-remote" />From a git remote</label>
      {fromRemote && <RemoteFields prefix="ws-new-project-remote" {...remote} onChange={(field, value) => setRemote((r) => ({ ...r, [field]: value }))} />}
 {!fromRemote && templatesOf(kinds.data, kind).length > 0 && (
        <select className="input" aria-label="Start from" value={template} onChange={(e) => setTemplate(e.target.value)} data-testid="ws-new-project-template">
          <option value="">Empty project</option>
          {templatesOf(kinds.data, kind).map((t) => <option key={t.name} value={t.name}>{t.title}</option>)}
        </select>
      )}
      <input className="input" aria-label="Project title" placeholder="Title (optional)" value={title} onChange={(e) => setTitle(e.target.value)} data-testid="ws-new-project-title" />
      {!fromRemote && <input className="input mono" aria-label="Workspace" title="The workspace (git repository) to put the project in: one that exists gets it as a new folder. Left empty: a workspace of the project's name." placeholder="workspace (optional)" value={workspace} onChange={(e) => setWorkspace(e.target.value)} data-testid="ws-new-project-workspace" />}
      {!fromRemote && workspace.trim() !== '' && <input className="input mono" aria-label="Folder in the workspace" placeholder={`folder (${id.trim() || 'the project id'})`} value={folder} onChange={(e) => setFolder(e.target.value)} data-testid="ws-new-project-path" />}
      <button type="submit" className="btn btn-primary" disabled={!state.enabled} data-testid="ws-new-project-create">Make project</button>
      <button type="button" className="btn" data-testid="ws-new-project-cancel" onClick={() => setOpen(false)}>Cancel</button>
      {chosen && <span className="hint" data-testid="ws-new-project-kind-help">{chosen.description} Published to {publishesTo(chosen.publishes)}.</span>}
      {templatesOf(kinds.data, kind).find((t) => t.name === template) && <span className="hint" data-testid="ws-new-project-template-help">{templatesOf(kinds.data, kind).find((t) => t.name === template)!.description}</span>}
      {state.why && <span className="hint" data-testid="ws-new-project-problem">{state.why}</span>}
      <ErrorBanner error={create.error} />
    </form>
  )
}

/** The workspaces this Workspace server hosts, each with its projects and its drafts: make a project or a draft, remove a project, abandon your draft, read what happened to it. */
export function WorkspacesPage() {
  const hosted = useQuery({ queryKey: ['workspace', 'hosted'], queryFn: workspaceApi.hosted })
  const canWrite = useIsAdmin()
  const groups = hosted.data ? workspaceGroups(hosted.data.workspaces ?? [], hosted.data.projects ?? []) : []
  return (
    <WorkspaceShell crumbs={[{ label: 'Workspaces', heading: true }]}>
      <div className="pane" data-testid="ws-projects">
        <div className="page-head">
          <h1 className="page-title">Workspaces</h1>
          <div className="row" style={{ gap: 10, alignItems: 'center' }}><NewProject canWrite={canWrite} /></div>
        </div>
        <ErrorBanner error={hosted.error} />
        {hosted.isLoading && <div className="empty" data-testid="ws-projects-loading">Loading...</div>}
        {hosted.data && groups.length === 0 && <div className="empty" data-testid="ws-projects-empty">This server hosts no project yet.{canWrite ? ' Make one with New project.' : ''}</div>}
        {groups.map((g) => <WorkspaceCard key={g.workspace.id} group={g} canWrite={canWrite} />)}
        <OutboundList api={{ get: workspaceApi.outbound, set: workspaceApi.setOutbound }} canEdit={canWrite} server="the Workspace" queryKey={['workspace']} />
      </div>
    </WorkspaceShell>
  )
}
