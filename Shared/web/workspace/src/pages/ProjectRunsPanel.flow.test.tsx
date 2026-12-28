// @vitest-environment happy-dom
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { MemoryRouter } from 'react-router-dom'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { ModuleProvider } from '@dbdatakit/shell'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ProjectRunsPanel } from './ProjectRunsPanel'

;(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true

/** The console in memory: one served build of the draft, the answer of a view and the run it left, whose record holds no value. */
function fakeConsole() {
  const asked: { path: string; body: unknown }[] = []
  const reply = (body: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }))
  const fetcher = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = new URL(String(input), 'http://localhost')
    asked.push({ path: `${init?.method ?? 'GET'} ${url.pathname}`, body: init?.body ? JSON.parse(String(init.body)) : null })
    if (url.pathname === '/api/deploys') return reply({ deploys: [{ id: 'deploy-1', build: 'b1', outcome: 'ok', product: 'runner', target: 'runner-1', target_name: 'runners-eu', name: 'shop', channel: 'dev', version: 1, mode: 'serve', tasks: ['key_map_show'] }] })
    if (url.pathname === '/api/deploys/deploy-1/runs') return reply({ state: 'done', run_id: 'run-1', answer: { view: 'key_map_show', exit_code: 0, document: { data: { rows: 1, entries: [{ value: 1, text: 'SAP' }] } } } })
    if (url.pathname === '/api/deploys/deploy-1/runs/run-1') return reply({ run: { id: 'run-1', task: 'key_map_show', outcome: 'succeeded', started: '', finished: 'now', version: '1', failure: null, steps: [{ key: 'key_map_show', started: '', completed: '', result: { view: 'key_map_show', exit_code: 0, document: { data: { rows: 1, entries: null } } } }] } })
    return reply({ error: `no ${url.pathname}` }, 404)
  })
  return { asked, fetcher }
}

let root: Root
let host: HTMLDivElement

const settle = async (n = 15) => { for (let i = 0; i < n; i++) await act(async () => { await new Promise((r) => setTimeout(r, 5)) }) }
const q = (sel: string) => host.querySelector(sel) as HTMLElement | null

describe('a view of the Runs tab asked for values', () => {
  let server: ReturnType<typeof fakeConsole>
  beforeEach(() => { server = fakeConsole(); vi.stubGlobal('fetch', server.fetcher) })
  afterEach(() => { act(() => root.unmount()); host.remove(); vi.unstubAllGlobals() })

  it('shows the values the run answered, which its record does not hold', async () => {
    host = document.createElement('div')
    document.body.appendChild(host)
    root = createRoot(host)
    await act(async () => {
      root.render(
        <MemoryRouter>
          <ModuleProvider info={{ basePath: '/servers/ws-1', apiBase: '/relay/ws-1' }}>
            <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
              <ProjectRunsPanel project="p" id="d" kind="build" paths={['connections/warehouse.yaml']} />
            </QueryClientProvider>
          </ModuleProvider>
        </MemoryRouter>,
      )
    })
    await settle()
    const key = q('input[aria-label="key"]') as HTMLInputElement
    await act(async () => {
      Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')!.set!.call(key, 'customer_key')
      key.dispatchEvent(new Event('input', { bubbles: true }))
    })
    await act(async () => { q('[data-testid="wsp-runs-view-show_values"]')!.click() })
    await act(async () => { q('[data-testid="wsp-runs-view-run"]')!.click() })
    await settle()
    expect(q('[data-testid="wsp-runs-view-result"]')!.textContent).toContain('SAP')
    expect(q('[data-testid="wsp-runs-values"]')).not.toBeNull()
    expect(server.asked.find((a) => a.path === 'POST /api/deploys/deploy-1/runs')!.body).toMatchObject({ task: 'key_map_show', answer: true, inputs: { show_values: 'true' } })
  })
})

/** The console in memory with a replication set served in production: its drain `orders` and the set's `trial`, and the trial's run with the pass it recorded. */
function syncConsole(reads: { before: string | null; after: string | null } = { before: null, after: null }) {
  const asked: { path: string; body: unknown }[] = []
  const reply = (body: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }))
  const fetcher = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = new URL(String(input), 'http://localhost')
    asked.push({ path: `${init?.method ?? 'GET'} ${url.pathname}`, body: init?.body ? JSON.parse(String(init.body)) : null })
    if (url.pathname === '/api/deploys') return reply({ deploys: [{ id: 'deploy-1', build: 'b1', outcome: 'ok', product: 'runner', target: 'runner-1', target_name: 'runners-eu', name: 'sales-sync', channel: 'prod', version: 3, mode: 'serve', tasks: ['orders', 'trial'] }] })
    if (url.pathname === '/api/deploys/deploy-1/runs') return reply({ run: { run_id: 'run-7', task: 'trial', package: 'sales-sync', channel: 'prod', version: '3', target: 'runners-eu', runner: 'runners-eu', on_behalf_of: 'ana', warning: reads.after } })
    if (url.pathname === '/api/deploys/deploy-1/production-read-warning') return reply({ warning: reads.before })
    if (url.pathname === '/api/deploys/deploy-1/runs/run-7') return reply({ run: { id: 'run-7', task: 'trial', outcome: 'succeeded', started: '', finished: 'now', version: '3', failure: null, steps: [{ key: 'x', started: '', completed: '', result: { mapping: 'lines', kind: 'BulkLoad', status: 'Succeeded', rowsRead: 25, rowsWritten: 25 } }] } })
    return reply({ error: `no ${url.pathname}` }, 404)
  })
  return { asked, fetcher }
}

describe('a trial on the Runs tab of a Sync project', () => {
  let server: ReturnType<typeof syncConsole>
  beforeEach(() => { server = syncConsole(); vi.stubGlobal('fetch', server.fetcher) })
  afterEach(() => { act(() => root.unmount()); host.remove(); vi.unstubAllGlobals() })

  it('warns that production\'s tables are written, refuses a row count it cannot run, and starts the trial with the rows asked', async () => {
    host = document.createElement('div')
    document.body.appendChild(host)
    root = createRoot(host)
    await act(async () => {
      root.render(
        <MemoryRouter>
          <ModuleProvider info={{ basePath: '/servers/ws-1', apiBase: '/relay/ws-1' }}>
            <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
              <ProjectRunsPanel project="p" id="d" kind="sync" paths={['config/replications/orders/task.yaml', 'config/replications/orders/table-mappings/lines.yaml']} />
            </QueryClientProvider>
          </ModuleProvider>
        </MemoryRouter>,
      )
    })
    await settle()
    expect(q('[data-testid="wsp-runs-trial-production"]')!.textContent).toContain('prod is a production channel')
    const rows = q('[data-testid="wsp-runs-trial-rows"]') as HTMLInputElement
    const type = async (value: string) => act(async () => {
      Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')!.set!.call(rows, value)
      rows.dispatchEvent(new Event('input', { bubbles: true }))
    })
    await type('0')
    expect((q('[data-testid="wsp-runs-trial"]') as HTMLButtonElement).disabled).toBe(true)
    expect(q('[data-testid="wsp-runs-trial-why"]')!.textContent).toBe('A trial writes a whole number of rows, at least 1, into each table.')
    await type('25')
    await act(async () => { q('[data-testid="wsp-runs-trial"]')!.click() })
    await settle()
    expect(server.asked.find((a) => a.path === 'POST /api/deploys/deploy-1/runs')!.body).toMatchObject({ task: 'trial', served: true, inputs: { replication: 'orders', rows: '25', mapping: '' } })
    expect(q('[data-testid="wsp-runs-pass"]')!.textContent).toContain('lines: BulkLoad Succeeded, 25 read, 25 written')
  })
})

describe('a trial that reads production\'s data', () => {
  const before = "sales-sync/test/trial reads production's data: the slot 'crm' has no binding in 'test', so it reads the connection 'erp' that the production channel 'prod' binds it to."
  const after = `${before} The run is given the read login of that connection only, never a write login.`
  let server: ReturnType<typeof syncConsole>
  beforeEach(() => { server = syncConsole({ before, after }); vi.stubGlobal('fetch', server.fetcher) })
  afterEach(() => { act(() => root.unmount()); host.remove(); vi.unstubAllGlobals() })

  it('shows the Runner\'s warning beside Try before the run, and the one the run\'s answer carries once it started', async () => {
    host = document.createElement('div')
    document.body.appendChild(host)
    root = createRoot(host)
    await act(async () => {
      root.render(
        <MemoryRouter>
          <ModuleProvider info={{ basePath: '/servers/ws-1', apiBase: '/relay/ws-1' }}>
            <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
              <ProjectRunsPanel project="p" id="d" kind="sync" paths={['config/replications/orders/task.yaml', 'config/replications/orders/table-mappings/lines.yaml']} />
            </QueryClientProvider>
          </ModuleProvider>
        </MemoryRouter>,
      )
    })
    await settle()
    expect(q('[data-testid="wsp-runs-trial-reads-production"]')!.textContent).toBe(`!${before}`)
    expect(server.asked.some((a) => a.path === 'GET /api/deploys/deploy-1/production-read-warning')).toBe(true)
    // the replication's own Run now and Load warn too
    expect(q('[data-testid="wsp-runs-reads-production"]')!.textContent).toBe(`!${before}`)
    expect(q('[data-testid="wsp-runs-warning"]')).toBeNull()

    await act(async () => { q('[data-testid="wsp-runs-trial"]')!.click() })
    await settle()
    expect(q('[data-testid="wsp-runs-warning"]')!.textContent).toBe(`!${after}`)
  })
})
