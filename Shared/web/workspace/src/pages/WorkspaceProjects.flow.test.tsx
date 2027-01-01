// @vitest-environment happy-dom
// A workspace of several projects: the Workspaces page groups projects and drafts by workspace, an administrator adds a project to `sales` and removes it (asked twice), the draft `ada-fix` of
// `sales` opens on one page listing `models` and `portal`, and one commit there takes both projects' edits.
import { act, type ReactNode } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { ModuleProvider } from '@dbdatakit/shell'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Change, ProjectSummary } from '../api'
import { changesByProject, removeProjectState, workspaceGroups } from '../model'
import { openDraftPath, workspaceDraftPath } from '../designers'
import { WorkspacesPage } from './WorkspacesPage'
import { DraftPage } from './DraftPage'

;(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true

const DRAFT = { id: 'u1-ada-fix', name: 'ada-fix', owner: 'Ada', mine: true, branch: 'ws/u1-ada-fix', base: 'a'.repeat(40), created: '2026-12-01T09:00:00Z' }
const project = (id: string, workspace: string, path: string, kind = 'build'): ProjectSummary => ({ id, kind, title: null, drafts: 1, created: '', remote: null, workspace, path })

function fakeWorkspace() {
  const sent: { method: string; path: string; body: unknown }[] = []
  // the server's workspaces: `sales` holds `models` and `portal` in folders, `orders` is a workspace of one project at its root
  const listed: Record<string, ProjectSummary[]> = {
    sales: [project('models', 'sales', 'models'), project('portal', 'sales', 'apps/portal', 'app')],
    orders: [project('orders', 'orders', '.', 'app')],
  }
  let committed = false
  const reply = (body: unknown, status = 200) => Promise.resolve(new Response(status === 204 ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }))
  const fetcher = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const path = decodeURIComponent(new URL(String(input), 'http://localhost').pathname).replace('/relay/ws-1', '')
    const method = init?.method ?? 'GET'
    const body = init?.body ? JSON.parse(String(init.body)) : null
    sent.push({ method, path, body })
    if (path === '/api/v1/workspaces' && method === 'GET') {
      return reply({
        projects: Object.values(listed).flat(),
        workspaces: Object.entries(listed).map(([id, ps]) => ({ id, title: null, projects: ps.map((p) => p.id), drafts: 1, remote: null, problem: null })),
      })
    }
    if (path === '/api/v1/project-kinds') return reply({ kinds: [] })
    if (path === '/api/v1/outbound') return reply({ entries: null, additions: [] })
    const added = /^\/api\/v1\/workspaces\/([^/]+)\/projects$/.exec(path)
    if (added && method === 'POST') {
      const b = body as { id: string; path?: string; kind?: string }
      const made = project(b.id, added[1], b.path ?? b.id, b.kind ?? 'app')
      listed[added[1]].push(made)
      return reply(made, 201)
    }
    const removed = /^\/api\/v1\/workspaces\/([^/]+)\/projects\/([^/]+)$/.exec(path)
    if (removed && method === 'DELETE') { listed[removed[1]] = listed[removed[1]].filter((p) => p.id !== removed[2]); return reply(null, 204) }
    if (/^\/api\/v1\/workspaces\/[^/]+\/drafts$/.test(path)) return reply({ drafts: [DRAFT] })
    const draft = `/api/v1/workspaces/sales/drafts/${DRAFT.id}`
    if (path === `${draft}/changes`) {
      return reply({
        changes: committed ? [] : [
          { path: 'models/orders.sql', status: 'modified', patch: '', before: 'a', after: 'b', sides: true },
          { path: 'apps/portal/app.yaml', status: 'modified', patch: '', before: 'a', after: 'b', sides: true },
        ],
        uncommitted: !committed, behind: 0,
      })
    }
    if (path === `${draft}/history`) return reply({ commits: committed ? [{ sha: 'c'.repeat(40), message: 'Orders in both', author: 'Ada', when: '2026-12-01T10:00:00Z' }] : [] })
    if (path === `${draft}/events`) return reply({ events: [] })
    if (path === `${draft}/commit`) { committed = true; return reply({ committed: true, sha: 'c'.repeat(40) }) }
    if (path === `${draft}/merge`) return reply({ merged: true, sha: 'd'.repeat(40) })
    return reply({ error: `no ${method} ${path}` }, 404)
  })
  return { sent, fetcher }
}

let root: Root
let host: HTMLDivElement
let server: ReturnType<typeof fakeWorkspace>
const settle = async (n = 20) => { for (let i = 0; i < n; i++) await act(async () => { await new Promise((r) => setTimeout(r, 5)) }) }
const q = (id: string) => host.querySelector(`[data-testid="${id}"]`) as HTMLElement | null
const all = (selector: string) => [...host.querySelectorAll(selector)] as HTMLElement[]
const click = async (id: string) => { const el = q(id); if (!el) throw new Error(`no ${id}: ${host.innerHTML}`); await act(async () => { el.click() }); await settle() }
const type = async (id: string, value: string) => {
  const el = q(id) as HTMLInputElement
  await act(async () => {
    Object.getOwnPropertyDescriptor(Object.getPrototypeOf(el), 'value')!.set!.call(el, value)
    el.dispatchEvent(new Event('input', { bubbles: true }))
  })
}

async function mount(at: string, node: ReactNode) {
  server = fakeWorkspace()
  vi.stubGlobal('fetch', server.fetcher)
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  host = document.createElement('div')
  document.body.appendChild(host)
  root = createRoot(host)
  await act(async () => {
    root.render(
      <MemoryRouter initialEntries={[at]}>
        <ModuleProvider info={{ basePath: '', apiBase: '/relay/ws-1' }}>
          <QueryClientProvider client={client}>
            <Routes>
              <Route path="/" element={node} />
              <Route path="/:workspace/:id" element={<DraftPage />} />
            </Routes>
          </QueryClientProvider>
        </ModuleProvider>
      </MemoryRouter>,
    )
  })
  await settle()
}

vi.mock('@dbdatakit/shell', async (original) => ({ ...(await original<typeof import('@dbdatakit/shell')>()), useIsAdmin: () => true }))

describe('a workspace of several projects', () => {
  afterEach(() => { act(() => root.unmount()); host.remove(); vi.unstubAllGlobals() })

  it('groups the projects and drafts by workspace, adds a project to sales and removes it', async () => {
    await mount('/', <WorkspacesPage />)
    expect(all('[data-testid="ws-card"]').map((c) => c.getAttribute('data-workspace'))).toEqual(['sales', 'orders'])
    expect(all('[data-testid="ws-card"][data-workspace="sales"] [data-testid="ws-project"]').map((r) => r.getAttribute('data-project'))).toEqual(['models', 'portal'])
    expect(q('ws-project-place-sales-portal')!.textContent).toBe('sales/apps/portal')
    // the project at the root of orders is the whole workspace: it is not removed
    expect((q('ws-project-remove-orders-orders') as HTMLButtonElement).disabled).toBe(true)
    // a draft of sales opens on its page across the projects; one of orders on its one project's page
    expect(q(`ws-open-${DRAFT.id}`)!.getAttribute('href')).toBe(`/sales/${DRAFT.id}`)

    await type('ws-add-project-id-sales', 'models')
    expect(q('ws-add-project-why-sales')!.textContent).toContain('already')
    await type('ws-add-project-id-sales', 'ledger')
    await type('ws-add-project-path-sales', 'finance/ledger')
    await click('ws-add-project-go-sales')
    expect(server.sent.find((s) => s.method === 'POST')).toEqual({ method: 'POST', path: '/api/v1/workspaces/sales/projects', body: { id: 'ledger', path: 'finance/ledger' } })
    expect(all('[data-testid="ws-card"][data-workspace="sales"] [data-testid="ws-project"]').map((r) => r.getAttribute('data-project'))).toEqual(['models', 'portal', 'ledger'])

    // removing is asked twice, and keeping it changes nothing
    await click('ws-project-remove-sales-ledger')
    await click('ws-project-remove-cancel-sales-ledger')
    expect(server.sent.some((s) => s.method === 'DELETE')).toBe(false)
    await click('ws-project-remove-sales-ledger')
    await click('ws-project-remove-confirm-sales-ledger')
    expect(server.sent.find((s) => s.method === 'DELETE')!.path).toBe('/api/v1/workspaces/sales/projects/ledger')
    expect(all('[data-testid="ws-card"][data-workspace="sales"] [data-testid="ws-project"]').map((r) => r.getAttribute('data-project'))).toEqual(['models', 'portal'])
  })

  it('opens the draft ada-fix of sales on one page listing models and portal, and one commit takes both projects\' edits', async () => {
    await mount(`/sales/${DRAFT.id}`, <WorkspacesPage />)
    expect(all('[data-testid="wsd-project"]').map((r) => r.getAttribute('data-project'))).toEqual(['models', 'portal'])
    expect(q('wsd-open-portal')!.getAttribute('href')).toBe(`/sales/portal/${DRAFT.id}`)
    // the changes of both projects, each under its own
    expect(all('[data-testid="wsp-change-group"]').map((g) => g.getAttribute('data-project'))).toEqual(['models', 'portal'])
    expect(q('wsp-merge')!.textContent).toBe('Merge into the workspace')
    await type('wsp-commit-message', 'Orders in both')
    await click('wsp-commit')
    const commits = server.sent.filter((s) => s.path.endsWith('/commit'))
    expect(commits).toEqual([{ method: 'POST', path: `/api/v1/workspaces/sales/drafts/${DRAFT.id}/commit`, body: { message: 'Orders in both' } }])
    await click('wsp-merge')
    expect(server.sent.filter((s) => s.path.endsWith('/merge'))).toHaveLength(1)
    expect(q('wsd-merged')!.textContent).toContain('Merged into sales as dddddddd')
  })
})

describe('the parts of the screens', () => {
  it('groups projects under their workspace in the order workspace.yaml lists them', () => {
    const groups = workspaceGroups(
      [{ id: 'sales', projects: ['portal', 'models'] }],
      [project('models', 'sales', 'models'), project('portal', 'sales', 'apps/portal'), project('orders', 'orders', '.')],
    )
    expect(groups.map((g) => [g.workspace.id, g.projects.map((p) => p.id)])).toEqual([['sales', ['portal', 'models']], ['orders', ['orders']]])
  })

  it('puts each change under the project whose folder holds it, and the rest last', () => {
    const change = (path: string): Change => ({ path, status: 'modified', patch: '', before: null, after: null, sides: false })
    const groups = changesByProject([change('workspace.yaml'), change('apps/portal/app.yaml'), change('models/a.sql'), change('modelsx/b.sql')], [{ id: 'models', path: 'models' }, { id: 'portal', path: 'apps/portal' }])
    expect(groups.map((g) => [g.project, g.changes.map((c) => c.path)])).toEqual([['models', ['models/a.sql']], ['portal', ['apps/portal/app.yaml']], [null, ['workspace.yaml', 'modelsx/b.sql']]])
  })

  it('says why a project cannot be removed', () => {
    expect(removeProjectState({ canWrite: false, atRoot: false, followsRemote: false, busy: false }).why).toContain('administrator')
    expect(removeProjectState({ canWrite: true, atRoot: true, followsRemote: false, busy: false }).why).toContain('root')
    expect(removeProjectState({ canWrite: true, atRoot: false, followsRemote: true, busy: false }).why).toContain('in a draft')
    expect(removeProjectState({ canWrite: true, atRoot: false, followsRemote: false, busy: false })).toEqual({ enabled: true, why: null })
  })

  it('opens a draft of one project on that project, and a draft of several on its page across them', () => {
    expect(openDraftPath('orders', [{ id: 'orders', workspace: 'orders' }], 'd1')).toBe('/orders/orders/d1')
    expect(openDraftPath('sales', [{ id: 'models', workspace: 'sales' }], 'd1')).toBe('/sales/models/d1')
    expect(openDraftPath('sales', [{ id: 'models', workspace: 'sales' }, { id: 'portal', workspace: 'sales' }], 'd1')).toBe(workspaceDraftPath('sales', 'd1'))
  })
})
