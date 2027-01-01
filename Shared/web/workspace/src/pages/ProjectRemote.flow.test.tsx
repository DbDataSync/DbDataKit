// @vitest-environment happy-dom
// A project that follows a git remote: the card says when the remote has moved and an administrator gives it one (the login only as a vault reference); a draft is updated from the
// project, a conflict is listed until it is resolved or undone, and a merge pushes the branch and shows the pull request's link.
import { act, type ReactNode } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { MemoryRouter } from 'react-router-dom'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { ModuleProvider } from '@dbdatakit/shell'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { ProjectSummary } from '../api'
import { pulledLine, remoteLine, remoteProblem } from '../model'
import { ProjectRemoteSection } from './WorkspacesPage'
import { ChangesPanel } from './WorkspacePage'

;(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true

const REMOTE = { url: 'https://github.com/acme/orders.git', branch: 'main', credential: 'vault:git/acme#token', fetched_at: '2026-12-01T10:00:00Z', head: 'b'.repeat(40), moved: true, failure: null }

function fakeWorkspace() {
  const sent: { method: string; path: string; body: unknown }[] = []
  let updating: string | null = null
  let markers = true
  const reply = (body: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }))
  const fetcher = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const path = decodeURIComponent(new URL(String(input), 'http://localhost').pathname).replace('/relay/ws-1', '')
    const method = init?.method ?? 'GET'
    sent.push({ method, path, body: init?.body ? JSON.parse(String(init.body)) : null })
    const draft = '/api/v1/workspaces/orders/drafts/ada-fix'
    if (path === '/api/v1/workspaces/orders/fetch') return reply({ id: 'orders', remote: REMOTE })
    if (path === '/api/v1/workspaces/orders/remote') return reply({ id: 'orders', remote: { ...REMOTE, moved: false }, outcome: 'pushed' })
    if (path === `${draft}/changes`) return reply({ changes: [], uncommitted: updating !== null, behind: updating ? 0 : 2, updating, conflicts: updating ? ['views/orders.yaml'] : [], unresolved: updating && markers ? ['views/orders.yaml'] : [] })
    if (path === `${draft}/history`) return reply({ commits: [{ sha: 'c'.repeat(40), message: 'Title the grid', author: 'Ada', when: '2026-12-01T09:00:00Z' }] })
    if (path === `${draft}/pull`) { updating = REMOTE.head; return reply({ status: 'conflicts', sha: null, conflicts: ['views/orders.yaml'] }) }
    if (path === `${draft}/pull/abort`) { updating = null; return reply({ aborted: true }) }
    if (path === `${draft}/merge`) return reply({ merged: false, pushed: true, branch: 'ws/ada/fix', pull_request_url: 'https://github.com/acme/orders/compare/main...ws/ada/fix?expand=1' })
    return reply({ error: `no ${method} ${path}` }, 404)
  })
  return { sent, fetcher, resolve: () => { markers = false } }
}

let root: Root
let host: HTMLDivElement
let server: ReturnType<typeof fakeWorkspace>
const settle = async (n = 20) => { for (let i = 0; i < n; i++) await act(async () => { await new Promise((r) => setTimeout(r, 5)) }) }
const q = (id: string) => host.querySelector(`[data-testid="${id}"]`) as HTMLElement | null
const click = async (id: string) => { const el = q(id); if (!el) throw new Error(`no ${id}: ${host.innerHTML}`); await act(async () => { el.click() }); await settle() }
const type = async (id: string, value: string) => {
  const el = q(id) as HTMLInputElement
  await act(async () => {
    Object.getOwnPropertyDescriptor(Object.getPrototypeOf(el), 'value')!.set!.call(el, value)
    el.dispatchEvent(new Event('input', { bubbles: true }))
  })
}

async function mount(node: ReactNode) {
  server = fakeWorkspace()
  vi.stubGlobal('fetch', server.fetcher)
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  host = document.createElement('div')
  document.body.appendChild(host)
  root = createRoot(host)
  await act(async () => {
    root.render(<MemoryRouter><ModuleProvider info={{ basePath: '/servers/ws-1', apiBase: '/relay/ws-1' }}><QueryClientProvider client={client}>{node}</QueryClientProvider></ModuleProvider></MemoryRouter>)
  })
  await settle()
}

const project = (remote: ProjectSummary['remote']): ProjectSummary => ({ id: 'orders', kind: 'build', title: null, workspaces: 1, created: '', remote })

describe('a project that follows a git remote', () => {
  afterEach(() => { act(() => root.unmount()); host.remove(); vi.unstubAllGlobals() })

  it('fetches the remote when the card opens and says it has moved', async () => {
    await mount(<ProjectRemoteSection project={project({ ...REMOTE, moved: false, fetched_at: null })} canWrite={false} />)
    expect(server.sent.some((s) => s.method === 'POST' && s.path === '/api/v1/workspaces/orders/fetch')).toBe(true)
    expect(q('ws-remote-line-orders')!.getAttribute('data-tone')).toBe('moved')
    expect(q('ws-remote-line-orders')!.textContent).toContain('new commits (now bbbbbbbb)')
    expect(q('ws-remote-edit-orders')).toBeNull()   // a viewer reads it and changes nothing
  })

  it('is given a remote by an administrator, whose login is a vault reference and never a token', async () => {
    await mount(<ProjectRemoteSection project={project(null)} canWrite />)
    expect(q('ws-remote-none-orders')).not.toBeNull()
    expect(server.sent.some((s) => s.path.endsWith('/fetch'))).toBe(false)   // nothing to fetch
    await click('ws-remote-edit-orders')
    await type('ws-remote-orders-url', 'https://ada:ghp_x@github.com/acme/orders.git')
    expect(q('ws-remote-problem-orders')!.textContent).toContain('login in it')
    expect((q('ws-remote-save-orders') as HTMLButtonElement).disabled).toBe(true)
    await type('ws-remote-orders-url', 'https://github.com/acme/orders.git')
    await type('ws-remote-orders-credential', 'ghp_x')
    expect(q('ws-remote-problem-orders')!.textContent).toContain('vault reference')
    await type('ws-remote-orders-credential', 'vault:git/acme#token')
    await click('ws-remote-save-orders')
    expect(server.sent.find((s) => s.method === 'PUT')!.body).toEqual({ remote: { url: 'https://github.com/acme/orders.git', credential: 'vault:git/acme#token' } })
    expect(q('ws-remote-outcome-orders')!.textContent).toContain('pushed to the remote')
  })

  it('updates a draft, lists the conflicting file until it is resolved, undoes the update, and merges by pushing', async () => {
    const merged = vi.fn()
    await mount(<ChangesPanel project="orders" id="ada-fix" editable canWrite onMerged={merged} />)
    expect(q('wsp-behind')!.textContent).toContain('2 commits this draft does not have')
    await click('wsp-pull')
    expect(q('wsp-updating')!.textContent).toContain('views/orders.yaml')
    expect(q('wsp-update-conflict')!.getAttribute('data-unresolved')).toBe('true')
    expect((q('wsp-pull') as HTMLButtonElement).disabled).toBe(true)   // one update at a time
    await click('wsp-pull-abort')
    expect(q('wsp-updating')).toBeNull()
    await click('wsp-merge')
    expect(merged).not.toHaveBeenCalled()   // the draft stays: it is merged where the remote lives
    expect(q('wsp-merge-pull-request')!.getAttribute('href')).toBe('https://github.com/acme/orders/compare/main...ws/ada/fix?expand=1')
  })
})

describe('the sentences of a remote', () => {
  it('names a failed fetch and an update', () => {
    expect(remoteLine({ ...REMOTE, moved: false, failure: 'The remote https://github.com/acme/orders.git could not be fetched: no route.' }).tone).toBe('failed')
    expect(remoteLine({ ...REMOTE, moved: false }).text).toBe('Follows https://github.com/acme/orders.git (main), at bbbbbbbb.')
    expect(remoteProblem({ url: 'git@github.com:acme/orders.git', credential: '' })).toBeNull()
    expect(pulledLine({ status: 'fast-forward', sha: 'a'.repeat(40), conflicts: [] })).toBe('The draft moved forward to aaaaaaaa.')
    expect(pulledLine({ status: 'up-to-date', sha: null, conflicts: [] })).toContain('already has')
  })
})
