// @vitest-environment happy-dom
// The operations of a Build project on the Runs tab, against a channel that serves one version while the newest deploy put another on the Runner: Dry run and Apply of a line run the same version.
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { MemoryRouter } from 'react-router-dom'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { ModuleProvider, PRODUCT } from '@dbdatakit/shell'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { OPERATIONS_ROUTE } from '../deploys'
import { ProjectRunsPanel } from './ProjectRunsPanel'

;(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true

/** The statements each version's operations run: the channel serves version 2, and the newest deploy staged version 3. */
const STATEMENTS = { served: 'CREATE TABLE ref.country (code varchar(2))', staged: 'CREATE TABLE ref.country (code varchar(3))' }

function fakeConsole() {
  /** The version each run started, in order, with whether it was refused for statements that are not that version's. */
  const started: { task: string; version: 'served' | 'staged'; dryRun: boolean; refused: boolean }[] = []
  let deploy = 'd-ops'
  const reply = (body: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }))
  const fetcher = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = new URL(String(input), 'http://localhost')
    const path = decodeURIComponent(url.pathname)
    if (path === '/api/deploys') {
      return reply({ deploys: [{ id: deploy, workspace_server: 'ws-1', project: 'p', workspace: 'd', build: 'b1', item: OPERATIONS_ROUTE, kind: 'build', target: 'r-1', target_name: 'runners-eu', product: 'runner', route: OPERATIONS_ROUTE, name: 'p-ops', channel: 'prod', version: 3, mode: 'stage', tasks: ['apply_plan', 'ack', 'sample_data', 'seeds'], outcome: 'ok' }] })
    }
    if (path === '/api/instances') return reply([{ id: 'r-1', name: 'runners-eu', product: PRODUCT.runner }])
    if (path.endsWith('/production-read-warning')) return reply({ warning: null })
    if (/^\/api\/deploys\/[^/]+\/runs$/.test(path) && init?.method === 'POST') {
      const body = JSON.parse(String(init.body)) as { task: string; served?: boolean; dryRun?: boolean; statements?: string }
      const version = body.served ? 'served' : 'staged'
      // the task compares the approved statements with those of the version it runs
      const refused = body.statements !== undefined && body.task !== 'apply_plan' && body.statements !== STATEMENTS[version]
      started.push({ task: body.task, version, dryRun: !!body.dryRun, refused })
      return reply({ run: { run_id: `run-${started.length}`, task: body.task, package: 'p-ops', channel: 'prod', version: '3', target: 'runners-eu', runner: 'runners-eu', on_behalf_of: 'ana', warning: null } })
    }
    const run = /\/runs\/run-(\d+)$/.exec(path)
    if (run) {
      const s = started[Number(run[1]) - 1]!
      return reply({ run: { id: `run-${run[1]}`, task: s.task, outcome: s.refused ? 'failed' : 'succeeded', started: '', finished: 'now', version: '3', failure: s.refused ? { kind: 'permanent', message: 'the statements differ from the approved ones' } : null,
        steps: [{ key: 'operation-result', started: '', completed: '', result: { operation: s.task, exit_code: 0, document: {}, statementText: STATEMENTS[s.version] } }] } })
    }
    return reply({ error: `no ${path}` }, 404)
  })
  return { started, fetcher, redeploy: () => { deploy = 'd-ops-2' } }
}

let root: Root
let host: HTMLDivElement
let server: ReturnType<typeof fakeConsole>
let client: QueryClient
const settle = async (n = 20) => { for (let i = 0; i < n; i++) await act(async () => { await new Promise((r) => setTimeout(r, 5)) }) }
const line = (task: string) => host.querySelector(`[data-testid="wsp-runs-operation"][data-task="${task}"]`) as HTMLElement
const at = (task: string, id: string) => line(task).querySelector(`[data-testid="${id}"]`) as HTMLInputElement | null
const click = async (task: string, id: string) => { const el = at(task, id); if (!el) throw new Error(`no ${id} on ${task}: ${line(task).innerHTML}`); await act(async () => { el.click() }); await settle() }
const type = async (task: string, id: string, value: string) => {
  const el = at(task, id)!
  await act(async () => {
    Object.getOwnPropertyDescriptor(Object.getPrototypeOf(el), 'value')!.set!.call(el, value)
    el.dispatchEvent(new Event('input', { bubbles: true }))
  })
}

async function mount() {
  server = fakeConsole()
  vi.stubGlobal('fetch', server.fetcher)
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  host = document.createElement('div')
  document.body.appendChild(host)
  root = createRoot(host)
  await act(async () => {
    root.render(
      <MemoryRouter>
        <ModuleProvider info={{ basePath: '/servers/ws-1', apiBase: '/relay/ws-1' }}>
          <QueryClientProvider client={client}><ProjectRunsPanel project="p" id="d" kind="build" paths={['connections/wh.yaml']} /></QueryClientProvider>
        </ModuleProvider>
      </MemoryRouter>,
    )
  })
  await settle()
}

afterEach(() => { act(() => root.unmount()); host.remove(); vi.unstubAllGlobals() })

describe('a Build operation while the channel serves another version than the deploy staged', () => {
  it.each(['sample_data', 'seeds'])('applies %s on the version its dry run was of, so the approved statements match', async (task) => {
    await mount()
    await click(task, 'wsp-runs-operation-dry-run')
    expect(at(task, 'wsp-runs-operation-statements')!.textContent).toBe(STATEMENTS.staged)
    await click(task, 'wsp-runs-operation-approve')
    await click(task, 'wsp-runs-operation-run')
    expect(server.started).toEqual([{ task, version: 'staged', dryRun: true, refused: false }, { task, version: 'staged', dryRun: false, refused: false }])
    expect(host.querySelector('[data-testid="wsp-runs-result"]')!.getAttribute('data-outcome')).toBe('succeeded')
  })

  it('runs apply_plan and ack on the deployed version, as their dry runs do', async () => {
    await mount()
    await type('apply_plan', 'wsp-runs-operation-plan', 'p1')
    await type('apply_plan', 'wsp-runs-operation-plan_text', 'ALTER TABLE t ADD c int')
    await click('apply_plan', 'wsp-runs-operation-dry-run')
    await click('apply_plan', 'wsp-runs-operation-approve')
    await click('apply_plan', 'wsp-runs-operation-run')
    for (const [field, value] of [['kind', 'drift'], ['name', 'marts.a'], ['reason', 'seen']] as const) await type('ack', `wsp-runs-operation-${field}`, value)
    await click('ack', 'wsp-runs-operation-run')
    expect(server.started.map((s) => `${s.task} ${s.version}${s.dryRun ? ' dry' : ''}`)).toEqual(['apply_plan staged dry', 'apply_plan staged', 'ack staged'])
  })

  it('asks for a new dry run when a newer deploy replaced the version the statements were read from', async () => {
    await mount()
    await click('seeds', 'wsp-runs-operation-dry-run')
    expect(at('seeds', 'wsp-runs-operation-statements')).not.toBeNull()
    server.redeploy()
    await act(async () => { await client.invalidateQueries({ queryKey: ['console', 'deploys'] }) })
    await settle()
    expect(at('seeds', 'wsp-runs-operation-statements')).toBeNull()
    expect(line('seeds').textContent).toContain('Run the dry run first')
  })
})
