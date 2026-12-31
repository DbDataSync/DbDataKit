import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ApiError, ErrorBanner, request, shellApi, useIsAdmin } from '@dbdatakit/shell'
import type { CreatedInvite, UserSummary } from '@dbdatakit/shell'
import { useAdminHost } from '../host'
import { HOME_ROLE, type HomeRole } from '@dbdatakit/shell'

const COLUMNS = '1.6fr 1.6fr 0.8fr 2fr'
const HOME_COLUMNS = '1.6fr 1.8fr 1fr 0.8fr'
const usersKey = ['users'] as const
const homeKey = ['identity-home'] as const

/** The identity home the console signs people in through: the Gateway that serves it, its address, and the app the console's roles are given in. */
type Home = { server: string; issuer: string; app: string }
/** The setting that names the home, with the Gateways a person can choose (`GET /api/identity/home/choice`). */
type Choice = { setting: string | null; server: string | null; name: string | null; issuer: string | null; problem: string | null; gateways: { id: string; name: string; group: string | null }[] }
/** What choosing another home answered. */
type Chosen = { name: string; warning: string | null }
const choiceKey = ['identity-home', 'choice'] as const
type HomePerson = { id: string; name: string; email: string | null; email_verified: boolean; enabled: boolean }
type HomeAssignment = { id: string; subject_kind: 'user' | 'group'; subject: string; scope: 'server' | 'project' | 'app'; target: string; roles: string[] }

/** The home's admin API on the Gateway that serves it, through the console's relay. */
const homeApi = (home: Home) => {
  const base = `/relay/${encodeURIComponent(home.server)}/api/v1/identity`
  return {
    people: () => request<{ people: HomePerson[] }>(`${base}/people`).then((r) => r.people),
    assignments: () => request<{ assignments: HomeAssignment[] }>(`${base}/assignments`).then((r) => r.assignments),
    // the invitation gives the role in the console's app and on the home's Gateway when it is redeemed, so an administrator invited here can edit people here too
    invite: (email: string, role: HomeRole) =>
      request<{ url: string; expires: string }>(`${base}/people`, { method: 'POST', body: JSON.stringify({ email, role, app: home.app, server: home.server }) }),
    disable: (id: string) => request<void>(`${base}/people/${encodeURIComponent(id)}`, { method: 'DELETE' }),
    enable: (id: string) => request<void>(`${base}/people/${encodeURIComponent(id)}/enable`, { method: 'POST', body: '{}' }),
  }
}

/** The home the console signs people in through, or null while no Gateway has joined. */
async function homeOf(): Promise<Home | null> {
  try { return await request<Home>('/api/identity/home') }
  catch (e) { if (e instanceof ApiError && e.status === 404) return null; throw e }
}

/**
 * Who signs in to the console. People are kept at the identity home of the Gateway group the console's settings name: they are listed, invited and disabled there, through the relay, and sign in through the home.
 * The console's own accounts are its break-glass administrators, who sign in with a passkey here when the home cannot be reached. Administrators only: the API enforces it, and this screen says so.
 * An invitation's link is shown once, because the code is hashed the moment it is made.
 */
export function UsersPage() {
  const { Frame } = useAdminHost()
  const isAdmin = useIsAdmin()
  const home = useQuery({ queryKey: homeKey, queryFn: homeOf, enabled: isAdmin })

  if (!isAdmin) {
    return (
      <Frame crumbs={[{ label: 'Users', heading: true }]}>
        <div className="pane"><div className="empty">This screen is for administrators.</div></div>
      </Frame>
    )
  }

  return (
    <Frame crumbs={[{ label: 'Users', heading: true }]}>
      <div className="pane" data-testid="users-page">
        <div className="page-head">
          <h1 className="page-title">Users</h1>
          <span className="page-note">People sign in through the identity home of one Gateway group. The break-glass administrators below sign in with a passkey of this console when the home cannot be reached.</span>
        </div>
        <ErrorBanner error={home.error} />
        {home.isLoading && <div className="empty">Loading…</div>}
        {home.data === null && (
          <div className="card" data-testid="home-none">
            <div className="card-body">
              This console has no identity home yet. Add a Gateway (Servers, Add a server): its identity home keeps the people who sign in here, and they are invited on this screen.
            </div>
          </div>
        )}
        <HomeChoice />
        {home.data && <HomePeople key={home.data.server} home={home.data} />}
        <BreakGlass />
      </div>
    </Frame>
  )
}

/** Which Gateway group's home people sign in through, and the choice of another. Shown once a Gateway has joined. */
function HomeChoice() {
  const queryClient = useQueryClient()
  const choice = useQuery({ queryKey: choiceKey, queryFn: () => request<Choice>('/api/identity/home/choice') })
  const [picked, setPicked] = useState('')
  const choose = useMutation({
    mutationFn: (gateway: string) => request<Chosen>('/api/identity/home/choice', { method: 'PUT', body: JSON.stringify({ gateway }) }),
    onSuccess: () => { setPicked(''); return queryClient.invalidateQueries({ queryKey: homeKey }) },
  })
  const data = choice.data
  if (!data || data.gateways.length === 0) return <ErrorBanner error={choice.error} />
  const gateway = data.gateways.find((g) => g.id === picked)
  return (
    <div className="card" style={{ marginBottom: 20 }} data-testid="identity-home-card">
      <div className="card-head"><span className="card-title">Identity home</span></div>
      <div className="card-body">
        <ErrorBanner error={choose.error} />
        <div data-testid="identity-home-current">{data.name ? `People sign in through ${data.name} at ${data.issuer}.` : 'Nobody signs in through an identity home yet.'}</div>
        {data.problem && <div className="hint" data-testid="identity-home-problem">{data.problem}</div>}
        {choose.data?.warning && <div className="hint" data-testid="identity-home-warning">{choose.data.warning}</div>}
        <div className="row" style={{ gap: 10, marginTop: 12 }}>
          <select className="input" value={picked} onChange={(e) => setPicked(e.target.value)} data-testid="identity-home-select">
            <option value="">Choose a Gateway</option>
            {data.gateways.filter((g) => g.id !== data.server).map((g) => (
              <option key={g.id} value={g.id}>{g.group ? `${g.name} (group ${g.group})` : g.name}</option>
            ))}
          </select>
          <button type="button" className="btn" disabled={!gateway || choose.isPending} data-testid="identity-home-change-button" onClick={() => {
            if (window.confirm(`Sign people in through ${gateway!.name}? Everyone signed in through the current identity home is signed out, you too if you signed in that way, and needs an account at ${gateway!.name}. MCP clients' tokens from the current identity home stop working. The break-glass administrators still sign in with their passkeys.`)) choose.mutate(gateway!.id)
          }}>
            Change the identity home
          </button>
        </div>
      </div>
    </div>
  )
}

function HomePeople({ home }: { home: Home }) {
  const queryClient = useQueryClient()
  const api = homeApi(home)
  const peopleKey = ['identity-home', home.server, 'people']
  const people = useQuery({ queryKey: peopleKey, queryFn: api.people })
  const assignments = useQuery({ queryKey: ['identity-home', home.server, 'assignments'], queryFn: api.assignments })
  const toggle = useMutation({
    mutationFn: ({ id, enabled }: { id: string; enabled: boolean }) => (enabled ? api.enable(id) : api.disable(id)),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: peopleKey }),
  })
  const [email, setEmail] = useState('')
  const [role, setRole] = useState<HomeRole>(HOME_ROLE.viewer)
  const [made, setMade] = useState<{ url: string; expires: string } | null>(null)
  const invite = useMutation({ mutationFn: () => api.invite(email.trim(), role), onSuccess: (m) => setMade(m) })

  /** The role a person holds in the console: an assignment in the console's app (a group's is not shown here). */
  const roleHere = (person: HomePerson) => {
    const held = (assignments.data ?? []).find((a) => a.subject_kind === 'user' && a.subject === person.id && a.scope === 'app' && a.target === home.app)
    if (!held || held.roles.length === 0) return '—'
    return held.roles.includes(HOME_ROLE.admin) ? 'Administrator' : 'Viewer'
  }

  return (
    <>
      <ErrorBanner error={people.error ?? assignments.error ?? toggle.error ?? invite.error} />
      <div className="card flush" data-testid="home-people">
        <div className="card-head"><span className="card-title">People</span><span className="hint mono">{home.issuer}</span></div>
        <div className="grid-head" style={{ gridTemplateColumns: HOME_COLUMNS, gap: 14 }}>
          <span>Name</span><span>Email</span><span>Role here</span><span>Enabled</span>
        </div>
        {people.isLoading && <div className="empty">Loading…</div>}
        {(people.data ?? []).map((person) => (
          <div key={person.id} className="grid-row" style={{ gridTemplateColumns: HOME_COLUMNS, gap: 14 }} data-testid={`home-person-row-${person.name}`}>
            <span>{person.name}</span>
            <span className="mono">{person.email ?? '—'}</span>
            <span data-testid="home-person-role">{roleHere(person)}</span>
            <input type="checkbox" checked={person.enabled} disabled={toggle.isPending} onChange={(e) => toggle.mutate({ id: person.id, enabled: e.target.checked })} data-testid="home-person-enabled-checkbox" />
          </div>
        ))}
      </div>

      <div className="card" style={{ marginTop: 20 }}>
        <div className="card-head"><span className="card-title">Invite someone</span></div>
        <div className="card-body">
          <div className="row" style={{ gap: 10 }}>
            <select className="input" value={role} onChange={(e) => setRole(e.target.value as HomeRole)} data-testid="home-invite-role-select">
              <option value={HOME_ROLE.viewer}>Viewer</option>
              <option value={HOME_ROLE.admin}>Administrator</option>
            </select>
            <input className="input" type="email" placeholder="Their email address" value={email} onChange={(e) => setEmail(e.target.value)} data-testid="home-invite-email-field" />
            <button type="button" className="btn btn-primary" disabled={invite.isPending || !email.trim()} onClick={() => invite.mutate()} data-testid="home-invite-create-button">
              Make an invitation link
            </button>
          </div>
          {made && (
            <div style={{ marginTop: 12 }} data-testid="home-invite-created">
              <span className="hint">Send this link to the person: they make a passkey at the identity home and sign in to this console through it. It works once, until {new Date(made.expires).toLocaleString()}, and cannot be shown again.</span>
              <input className="input mono" readOnly value={made.url} onFocus={(e) => e.currentTarget.select()} data-testid="home-invite-link" />
            </div>
          )}
        </div>
      </div>
    </>
  )
}

function BreakGlass() {
  const queryClient = useQueryClient()
  const users = useQuery({ queryKey: usersKey, queryFn: shellApi.users.list })
  const update = useMutation({
    mutationFn: ({ id, changes }: { id: string; changes: { enabled?: boolean; email?: string } }) => shellApi.users.update(id, changes),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: usersKey }),
  })
  const removeCredential = useMutation({
    mutationFn: ({ id, credentialId }: { id: string; credentialId: string }) => shellApi.users.removeCredential(id, credentialId),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: usersKey }),
  })
  const [inviteEmail, setInviteEmail] = useState('')
  const [invite, setInvite] = useState<CreatedInvite | null>(null)
  const makeInvite = useMutation({
    mutationFn: (forUserId?: string) => shellApi.invites.create(forUserId, forUserId ? undefined : inviteEmail.trim()),
    onSuccess: (created) => setInvite(created),
  })

  return (
    <>
      <ErrorBanner error={users.error ?? update.error ?? removeCredential.error ?? makeInvite.error} />
      <div className="card flush" style={{ marginTop: 20 }} data-testid="users-table">
        <div className="card-head"><span className="card-title">Break-glass administrators</span></div>
        <div className="grid-head" style={{ gridTemplateColumns: COLUMNS, gap: 14 }}>
          <span>Name</span><span>Email</span><span>Enabled</span><span>Ways to sign in</span>
        </div>
        {users.isLoading && <div className="empty">Loading…</div>}
        {(users.data ?? []).map((user) => (
          <UserRow
            key={user.id}
            user={user}
            busy={update.isPending || removeCredential.isPending}
            onEnabled={(enabled) => update.mutate({ id: user.id, changes: { enabled } })}
            onRemove={(credentialId) => removeCredential.mutate({ id: user.id, credentialId })}
            onInvite={() => makeInvite.mutate(user.id)}
            onEmail={(email) => update.mutate({ id: user.id, changes: { email } })}
          />
        ))}
      </div>

      <div className="card" style={{ marginTop: 20 }}>
        <div className="card-head"><span className="card-title">Invite a break-glass administrator</span></div>
        <div className="card-body">
          <div className="row" style={{ gap: 10 }}>
            <input className="input" type="email" placeholder="Their email address" value={inviteEmail} onChange={(e) => setInviteEmail(e.target.value)} data-testid="invite-email-field" />
            <button type="button" className="btn btn-primary" disabled={makeInvite.isPending || !inviteEmail.trim()} onClick={() => makeInvite.mutate(undefined)} data-testid="invite-create-button">
              Make an invitation link
            </button>
          </div>
          {invite && (
            <div style={{ marginTop: 12 }} data-testid="invite-created">
              <span className="hint">Send this link to the person. It works once, until {new Date(invite.expiresAtUtc).toLocaleString()}, and cannot be shown again.</span>
              <input className="input mono" readOnly value={invite.url} onFocus={(e) => e.currentTarget.select()} data-testid="invite-link" />
            </div>
          )}
        </div>
      </div>
    </>
  )
}

function UserRow({ user, busy, onEnabled, onRemove, onInvite, onEmail }: {
  user: UserSummary
  busy: boolean
  onEnabled: (enabled: boolean) => void
  onRemove: (credentialId: string) => void
  onInvite: () => void
  onEmail: (email: string) => void
}) {
  return (
    <div className="grid-row" style={{ gridTemplateColumns: COLUMNS, gap: 14 }} data-testid={`user-row-${user.displayName}`}>
      <span>{user.displayName}</span>
      <span className="row" style={{ gap: 6, flexWrap: 'wrap' }}>
        <span className="mono" title={user.emailVerified ? 'A Windows account with this address signs in as this administrator.' : 'Nobody has checked this address, so nothing is matched on it.'}>
          {user.email ?? '—'}{user.email && !user.emailVerified ? ' (unverified)' : ''}
        </span>
        <button type="button" className="btn btn-chrome" disabled={busy} data-testid="user-email-button" onClick={() => {
          const email = window.prompt(`The email address of ${user.displayName}:`, user.email ?? '')
          if (email && email.trim()) onEmail(email.trim())
        }}>{user.emailVerified ? 'Change' : 'Set'}</button>
      </span>
      <input type="checkbox" checked={user.enabled} disabled={busy} onChange={(e) => onEnabled(e.target.checked)} data-testid="user-enabled-checkbox" />
      <span className="row" style={{ gap: 8, flexWrap: 'wrap' }}>
        {user.credentials.map((credential) => (
          <span key={credential.id} className="badge" data-testid="user-credential">
            {credential.label ?? credential.method}
            <button type="button" className="btn btn-chrome" disabled={busy || user.credentials.length <= 1} title="Remove this way to sign in" onClick={() => onRemove(credential.id)}>×</button>
          </span>
        ))}
        <button type="button" className="btn" disabled={busy} onClick={onInvite} data-testid="user-invite-button">New invitation</button>
      </span>
    </div>
  )
}
