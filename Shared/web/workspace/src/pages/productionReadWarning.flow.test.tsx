// @vitest-environment happy-dom
// Every screen that starts a run through the console shows the Runner's "reads production" warning: beside the button before the run, and the one the run call answers with.
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { MemoryRouter } from 'react-router-dom'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { ModuleProvider, PRODUCT } from '@dbdatakit/shell'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { DraftProvider } from '../draft'
import { BuildComparePanel } from './BuildComparePanel'
import { BuildDeployPlan } from './BuildDeployPlan'
import { ProjectRunsPanel } from './ProjectRunsPanel'
import { StoreDeployPanel } from './StoreDeployPanel'
import { SyncLibrariesPanel } from './SyncLibrariesPanel'
import { SyncProvisioningPanel } from './SyncProvisioningPanel'

;(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true

const before = (task: string, of: string) => `before ${task} (${of})`
const after = (task: string) => `after ${task}`

/** One deploy of the draft to a Runner, as the console lists it. */
const deployed = (id: string, name: string, tasks: string[], route = 'x') => ({
  id, workspace_server: 'ws-1', project: 'p', workspace: 'd', build: 'b1', item: name, kind: 'sync', target: 'r-1', target_name: 'runners-eu', product: 'runner', route,
  name, channel: 'test', version: 3, mode: 'serve', tasks, outcome: 'ok',
})

/**
 * The console and the Workspace server in memory. The warning a run would carry says which task and which version it was asked for (`staged` or `served`); the run call's own warning says which task ran.
 */
function fakeConsole(deploys: ReturnType<typeof deployed>[]) {
  const asked: { path: string; body: { task?: string; served?: boolean; dryRun?: boolean } | null }[] = []
  const reply = (body: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }))
  const fetcher = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = new URL(String(input), 'http://localhost')
    const path = decodeURIComponent(url.pathname)
    const body = init?.body ? JSON.parse(String(init.body)) : null
    asked.push({ path: `${init?.method ?? 'GET'} ${path}${url.search}`, body })
    if (path === '/api/deploys' && init?.method === 'POST') return reply({ steps: [], deployed: {}, deploy: { id: 'staged-1', version: 4 } })
    if (path === '/api/deploys') return reply({ deploys })
    if (path === '/api/instances') return reply([{ id: 'r-1', name: 'runners-eu', product: PRODUCT.runner }])
    if (path.endsWith('/production-read-warning')) return reply({ warning: before(url.searchParams.get('task')!, `${path.split('/')[3]} ${url.searchParams.get('served') === 'true' ? 'served' : 'staged'}`) })
    if (/^\/api\/deploys\/[^/]+\/runs$/.test(path) && init?.method === 'POST') {
      const warning = after(body.task)
      if (body.answer) return reply({ state: 'done', run_id: 'run-1', runner: 'r-1', runner_name: 'runners-eu', channel: 'test', production: false, link: '', warning, answer: { exit_code: 0, ok: true, library: 'lib', connection: 'dw', document: {} } })
      return reply({ run: { run_id: 'run-1', task: body.task, package: 'p', channel: 'test', version: '3', target: 'runners-eu', runner: 'runners-eu', on_behalf_of: 'ana', warning } })
    }
    if (path.endsWith('/runs/run-1')) return reply({ run: { id: 'run-1', task: 't', outcome: 'succeeded', started: '', finished: 'now', version: '3', failure: null, steps: [] } })
    if (path.endsWith('/builds') && init?.method === 'POST') return reply({ id: 'b-9', status: 'succeeded' })
    if (path.endsWith('/builds/b-9')) return reply({ build: { id: 'b-9', status: 'succeeded' }, result: null })
    if (path.endsWith('/libraries')) return reply({ ok: true, diagnostics: [], data: { libraries: [{ id: 'lib', packages: [], restored: true, problem: null }] } })
    if (path.endsWith('/drivers')) return reply({ ok: true, diagnostics: [], data: { drivers: [], templates: [] } })
    if (path.endsWith('/provisioning-plan')) {
      return reply({ ok: true, diagnostics: [], data: { replication: 'orders', cache_generated_at: null, cache_server: null, mappings: [{ mapping: 'orders', source: null, target: null, source_plan: null, excluded: null, target_plan: { action: 'CreateTargetTable', state: 'missing', steps: [], warnings: [] } }] } })
    }
    if (path.endsWith('/files')) return reply({ files: [], truncated: false, max_file_bytes: 1 })
    if (path.includes('/files/')) return reply({ error: 'no such file' }, 404)
    return reply({ error: `no ${path}` }, 404)
  })
  const runs = () => asked.filter((a) => /^POST \/api\/deploys\/[^/]+\/runs$/.test(a.path)).map((a) => a.body!)
  return { asked, runs, fetcher }
}

let root: Root
let host: HTMLDivElement
const settle = async (n = 20) => { for (let i = 0; i < n; i++) await act(async () => { await new Promise((r) => setTimeout(r, 5)) }) }
const q = (sel: string) => host.querySelector(sel) as HTMLElement | null
const text = (id: string) => q(`[data-testid="${id}"]`)?.textContent ?? null
const click = async (id: string) => { const el = q(`[data-testid="${id}"]`); if (!el) throw new Error(`no ${id} in ${host.innerHTML.slice(0, 4000)}`); await act(async () => { el.click() }); await settle() }
const type = async (id: string, value: string) => {
  const el = q(`[data-testid="${id}"]`) as HTMLInputElement
  await act(async () => {
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')!.set!.call(el, value)
    el.dispatchEvent(new Event('input', { bubbles: true }))
  })
}

async function mount(node: React.ReactNode) {
  host = document.createElement('div')
  document.body.appendChild(host)
  root = createRoot(host)
  await act(async () => {
    root.render(
      <MemoryRouter>
        <ModuleProvider info={{ basePath: '/servers/ws-1', apiBase: '/relay/ws-1' }}>
          <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
            <DraftProvider project="p" id="d" kind="sync" canEdit>{node}</DraftProvider>
          </QueryClientProvider>
        </ModuleProvider>
      </MemoryRouter>,
    )
  })
  await settle()
}

let server: ReturnType<typeof fakeConsole>
const serve = (...deploys: ReturnType<typeof deployed>[]) => { server = fakeConsole(deploys); vi.stubGlobal('fetch', server.fetcher) }
beforeEach(() => serve())
afterEach(() => { act(() => root.unmount()); host.remove(); vi.unstubAllGlobals() })

describe('the Runs tab of a Build project', () => {
  beforeEach(() => serve(deployed('d-1', 'p', ['refresh', 'status', 'check', 'preflight']), deployed('d-ops', 'p-ops', ['sample_data'], 'operations-package')))

  it('warns beside every run button, of the version each one runs, and shows the run\'s warning once queued', async () => {
    await mount(<ProjectRunsPanel project="p" id="d" kind="build" paths={['connections/wh.yaml']} />)
    const beside = [...host.querySelectorAll('[data-testid="wsp-runs-reads-production"]')].map((e) => e.textContent!.slice(1))
    expect(beside.sort()).toEqual([
      before('check', 'd-1 served'), before('preflight', 'd-1 served'), before('refresh', 'd-1 served'), before('sample_data', 'd-ops served'), before('status', 'd-1 served'),
    ])
    const operation = [...q('[data-testid="wsp-runs-operation"][data-task="sample_data"]')!.querySelectorAll('[data-testid^="wsp-runs-reads-production"]')]
    expect(operation[0].previousElementSibling!.textContent).toBe('Dry run')
    expect(operation.map((e) => e.textContent!.slice(1))).toEqual([before('sample_data', 'd-ops staged'), before('sample_data', 'd-ops served')])

    await click('wsp-runs-run-now')
    expect(server.runs().at(-1)).toMatchObject({ task: 'refresh', served: true })
    expect(text('wsp-runs-warning')).toBe(`!${after('refresh')}`)

    // a dry run is of the version the deploy staged, which the console refuses together with "served"
    await click('wsp-runs-operation-dry-run')
    expect(server.runs().at(-1)).toMatchObject({ task: 'sample_data', dryRun: true })
    expect(server.runs().at(-1)).not.toHaveProperty('served')
  })
})

describe('the Compare tab', () => {
  beforeEach(() => serve(deployed('d-1', 'p', ['compare'])))

  it('warns beside Compare, of the staged version, and shows the run\'s warning', async () => {
    await mount(<BuildComparePanel project="p" id="d" paths={['connections/wh.yaml']} />)
    expect(text('wsp-compare-reads-production')).toBe(`!${before('compare', 'd-1 staged')}`)
    const select = q('[data-testid="wsp-compare-connection"]') as HTMLSelectElement
    await act(async () => { select.value = 'wh'; select.dispatchEvent(new Event('change', { bubbles: true })) })
    await type('wsp-compare-table', 'm.a')
    await type('wsp-compare-against', 'm.b')
    await click('wsp-compare-run')
    expect(text('wsp-compare-warning')).toBe(`!${after('compare')}`)
  })
})

describe('the Provisioning tab', () => {
  beforeEach(() => serve(deployed('d-1', 'p', ['provision'])))

  it('warns before Apply and shows the run\'s warning', async () => {
    await mount(<SyncProvisioningPanel project="p" id="d" paths={['config/replications/orders/task.yaml']} />)
    expect(text('wsp-prov-reads-production')).toBe(`!${before('provision', 'd-1 staged')}`)
    await click('wsp-prov-run')
    await click('wsp-prov-apply')
    expect(text('wsp-prov-warning-run')).toBe(`!${after('provision')}`)
  })
})

describe('the deploy plan', () => {
  beforeEach(() => serve(deployed('d-ops', 'p-ops', ['deploy_plan'], 'operations-package')))

  it('warns beside Make a plan and shows the run\'s warning', async () => {
    await mount(<BuildDeployPlan project="p" id="d" paths={['connections/wh.yaml']} canWrite />)
    expect(text('wsp-plan-reads-production')).toBe(`!${before('deploy_plan', 'd-ops staged')}`)
    await click('wsp-plan-make')
    expect(text('wsp-plan-warning')).toBe(`!${after('deploy_plan')}`)
  })
})

describe('the Deploy tab of a Store project', () => {
  beforeEach(() => serve({ ...deployed('d-old', 'model-territories', ['deploy', 'contract']), channel: 'prod' }))

  it('warns from the model\'s newest deploy on the channel, then from what it stages, and shows the run\'s warning', async () => {
    await mount(<StoreDeployPanel project="p" id="d" paths={['models/territories.yaml']} />)
    expect(text('wsp-deploy-reads-production')).toBe(`!${before('deploy', 'd-old staged')}`)
    expect(text('wsp-contract-reads-production')).toBe(`!${before('contract', 'd-old staged')}`)
    await type('wsp-deploy-connection', 'mdm')
    await click('wsp-deploy-dry')
    expect(text('wsp-deploy-reads-production')).toBe(`!${before('deploy', 'staged-1 staged')}`)
    expect(text('wsp-deploy-warning')).toBe(`!${after('deploy')}`)
    await click('wsp-contract-plan')
    expect(text('wsp-deploy-warning')).toBe(`!${after('contract')}`)
  })
})

describe('a library\'s validation', () => {
  beforeEach(() => serve(deployed('d-1', 'p', ['library-validate'])))

  it('warns beside Validate, then from what it stages, and shows the run\'s warning', async () => {
    await mount(<SyncLibrariesPanel project="p" id="d" paths={['config/connections/dw.yaml']} canWrite />)
    expect(text('wsp-library-reads-production')).toBe(`!${before('library-validate', 'd-1 staged')}`)
    await click('wsp-library-validate')
    expect(text('wsp-library-reads-production')).toBe(`!${before('library-validate', 'staged-1 staged')}`)
    expect(text('wsp-library-warning')).toBe(`!${after('library-validate')}`)
  })
})
