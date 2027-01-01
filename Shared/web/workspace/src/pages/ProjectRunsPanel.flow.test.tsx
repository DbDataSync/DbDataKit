// @vitest-environment happy-dom
// The Runs tab. A Build project's operations, against a channel that serves one version while the newest deploy put another on the Runner: Dry run and Apply of a line run the same version.
// A view asked for values and a Sync project's trial run the served version.
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { MemoryRouter } from 'react-router-dom'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { ModuleProvider, PRODUCT } from '@dbdatakit/shell'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { OPERATIONS_ROUTE } from '../deploys'
import { ProjectRunsPanel } from './ProjectRunsPanel'

;(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true

/** The statements each version's operations run: the channel serves version 2, and the newest deploy staged version 3. */
const STATEMENTS = { served: 'CREATE TABLE ref.country (code varchar(2))', staged: 'CREATE TABLE ref.country (code varchar(3))' }

function fakeConsole() {
  /** The version each run started, in order, with whether it was refused for statements that are not that version's. */
  const started: { task: string; version: 'served' | 'staged'; dryRun: boolean; refused: boolean }[] = []
  /** Each apply of a plan with statements, with the dry run it named and the consumers it allowed. */
  const applies: { checkedRun?: string; allowed?: string }[] = []
  let deploy = 'd-ops'
  const reply = (body: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }))
  const fetcher = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = new URL(String(input), 'http://localhost')
    const path = decodeURIComponent(url.pathname)
    if (path === '/api/deploys') {
      return reply({ deploys: [{ id: deploy, workspace_server: 'ws-1', workspace: 'p', project: 'p', draft: 'd', build: 'b1', item: OPERATIONS_ROUTE, kind: 'build', target: 'r-1', target_name: 'runners-eu', product: 'runner', route: OPERATIONS_ROUTE, name: 'p-ops', channel: 'prod', version: 3, mode: 'stage', tasks: ['apply_plan', 'ack', 'sample_data', 'seeds'], outcome: 'ok' }] })
    }
    if (path === '/api/instances') return reply([{ id: 'r-1', name: 'runners-eu', product: PRODUCT.runner }])
    if (path.endsWith('/production-read-warning')) return reply({ warning: null })
    if (/^\/api\/deploys\/[^/]+\/runs$/.test(path) && init?.method === 'POST') {
      const body = JSON.parse(String(init.body)) as { task: string; served?: boolean; dryRun?: boolean; statements?: string; checkedRun?: string; inputs?: Record<string, string> }
      const version = body.served ? 'served' : 'staged'
      // the task compares the approved statements with those of the version it runs
      const refused = body.statements !== undefined && body.task !== 'apply_plan' && body.statements !== STATEMENTS[version]
      if (body.task === 'apply_plan' && body.statements !== undefined) {
        applies.push({ checkedRun: body.checkedRun, allowed: body.inputs?.allow_consumers })
        // the console asks the linked Gateways: the plan drops a column the dashboard 'sales' in channel test reads, until it is allowed by name
        if (!(body.inputs?.allow_consumers ?? '').split(',').includes('sales@test'))
          return reply({ error: 'Cannot drop the column \'region\' of \'sales.orders\'.', consumers: [{ allow: 'sales@test', change: 'drop the column \'region\' of \'sales.orders\'', gateways: ['Edge gateway'], name: 'sales', kind: 'dashboard', channel: 'test' }] }, 409)
      }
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
  return { started, applies, fetcher, redeploy: () => { deploy = 'd-ops-2' } }
}

let root: Root
let host: HTMLDivElement
let server: ReturnType<typeof fakeConsole>
let client: QueryClient
const settle = async (n = 20) => { for (let i = 0; i < n; i++) await act(async () => { await new Promise((r) => setTimeout(r, 5)) }) }
const q = (sel: string) => host.querySelector(sel) as HTMLElement | null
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

describe('a Build operation while the channel serves another version than the deploy staged', () => {
  afterEach(() => { act(() => root.unmount()); host.remove(); vi.unstubAllGlobals() })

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
    await click('apply_plan', 'wsp-runs-consumer-allow')
    await click('apply_plan', 'wsp-runs-operation-run')
    for (const [field, value] of [['kind', 'drift'], ['name', 'marts.a'], ['reason', 'seen']] as const) await type('ack', `wsp-runs-operation-${field}`, value)
    await click('ack', 'wsp-runs-operation-run')
    expect(server.started.map((s) => `${s.task} ${s.version}${s.dryRun ? ' dry' : ''}`)).toEqual(['apply_plan staged dry', 'apply_plan staged', 'ack staged'])
  })

  it('applies a plan only after its dry run, shows the consumer a linked Gateway refused it for, and allows it by name', async () => {
    await mount()
    await type('apply_plan', 'wsp-runs-operation-plan', 'p1')
    await type('apply_plan', 'wsp-runs-operation-plan_text', 'ALTER TABLE sales.orders DROP COLUMN region')
    // Apply waits for the dry run: it reads which columns the plan takes away
    expect(line('apply_plan').textContent).toContain('Run the dry run first')
    expect(at('apply_plan', 'wsp-runs-operation-approve')).toBeNull()
    await click('apply_plan', 'wsp-runs-operation-dry-run')
    await click('apply_plan', 'wsp-runs-operation-approve')
    await click('apply_plan', 'wsp-runs-operation-run')
    // refused before it was queued: the consumer and its Gateway are named, with Allow
    const consumer = line('apply_plan').querySelector('[data-testid="wsp-runs-consumer"]') as HTMLElement
    expect(consumer.getAttribute('data-allow')).toBe('sales@test')
    expect(consumer.textContent).toContain('the dashboard \'sales\' in channel test, published on Edge gateway')
    await click('apply_plan', 'wsp-runs-consumer-allow')
    expect(at('apply_plan', 'wsp-runs-operation-allow_consumers')!.value).toBe('sales@test')
    // allowing a consumer needs no new dry run: the same dry run is named again
    expect(at('apply_plan', 'wsp-runs-operation-approve')).not.toBeNull()
    await click('apply_plan', 'wsp-runs-operation-run')
    expect(server.applies).toEqual([{ checkedRun: 'run-1', allowed: undefined }, { checkedRun: 'run-1', allowed: 'sales@test' }])
    expect(server.started.map((s) => `${s.task}${s.dryRun ? ' dry' : ''}`)).toEqual(['apply_plan dry', 'apply_plan'])
    expect(host.querySelector('[data-testid="wsp-runs-result"]')!.getAttribute('data-outcome')).toBe('succeeded')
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

/** The console in memory: one served build of the draft, the answer of a view and the run it left, whose record holds no value. */
function viewConsole() {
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

describe('a view of the Runs tab asked for values', () => {
  let server: ReturnType<typeof viewConsole>
  beforeEach(() => { server = viewConsole(); vi.stubGlobal('fetch', server.fetcher) })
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
