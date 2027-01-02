// @vitest-environment happy-dom
// The Designer's Provisioning tab shows the Runner's "reads production" warning before Apply, and the one the run call answers with. Apply runs the dry run of provision first,
// shows the statements it reported, and runs them only once the person approved them.
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { MemoryRouter } from 'react-router-dom'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ModuleProvider } from '@dbdatakit/shell'
import { DraftProvider } from '@dbdatakit/workspace'
import { ProvisioningTab } from './replication/ProvisioningTab'
import type { ReplicationTaskConfig } from './types'

;(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true

/** The statements the dry run of provision reports on the Runner. */
const STATEMENTS = 'CREATE TABLE "dbo"."orders" ("id" integer)'

/** Each run of provision started, with its body: a dry run, or the statements approved. */
let started: { dryRun?: boolean; statements?: string; inputs: Record<string, string> }[] = []

/** The console and the Workspace server in memory: a staged version, a plan with one table to create, and runs that warn: the dry run reports the statements, the approved run what it ran. */
function fakeConsole() {
  started = []
  const reply = (body: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }))
  return vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = new URL(String(input), 'http://localhost')
    const path = decodeURIComponent(url.pathname)
    if (path === '/api/deploys') return reply({ deploys: [{ id: 'd-1', target: 'r-1', target_name: 'runners-eu', product: 'runner', name: 'plant', channel: 'test', version: 4, mode: 'stage', outcome: 'ok', tasks: ['provision'] }] })
    if (path === '/api/deploys/d-1/production-read-warning') return reply({ warning: `before ${url.searchParams.get('task')}` })
    if (path === '/api/deploys/d-1/runs' && init?.method === 'POST') {
      started.push(JSON.parse(String(init.body)) as (typeof started)[number])
      return reply({ run: { run_id: `run-${started.length}`, warning: 'after provision' } })
    }
    const run = /^\/api\/deploys\/d-1\/runs\/run-(\d+)$/.exec(path)
    if (run) {
      const body = started[Number(run[1]) - 1]!
      const steps = body.dryRun
        ? [{ key: 'provision-statements-0', started: '', completed: '', result: { mapping: 'orders', statementText: STATEMENTS } }]
        : [{ key: 'provision-applied-0', started: '', completed: '', result: { steps: [{ title: 'Create the table dbo.orders', succeeded: true }] } }]
      return reply({ run: { id: `run-${run[1]}`, task: 'provision', outcome: 'succeeded', started: '', finished: 'now', version: '4', failure: null, steps } })
    }
    if (path.endsWith('/provisioning-plan')) {
      return reply({ ok: true, diagnostics: [], data: { replication: 'orders', cache_generated_at: null, cache_server: null, mappings: [{ mapping: 'orders', source: null, target: { connection: 'dw', table: 'dbo.orders' }, source_plan: null, excluded: null, target_plan: { action: 'CreateTargetTable', state: 'missing', steps: [{ object: 'dbo.t', description: 'Create', text: 'CREATE TABLE x', risk: 'safe', reasons: [], scope: 'table' }], warnings: [] } }] } })
    }
    if (path.endsWith('/files')) return reply({ files: [], truncated: false, max_file_bytes: 1 })
    return reply({ error: `no ${path}` }, 404)
  })
}

let root: Root
let host: HTMLDivElement
const settle = async (n = 20) => { for (let i = 0; i < n; i++) await act(async () => { await new Promise((r) => setTimeout(r, 5)) }) }
const q = (id: string) => host.querySelector(`[data-testid="${id}"]`) as HTMLElement | null

async function mount() {
  host = document.createElement('div')
  document.body.appendChild(host)
  root = createRoot(host)
  await act(async () => {
    root.render(
      <MemoryRouter>
        <ModuleProvider info={{ basePath: '/servers/ws-1', apiBase: '/relay/ws-1' }}>
          <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
            <DraftProvider project="plant" id="ws" kind="sync" canEdit>
              <ProvisioningTab project="plant" id="ws" replication="orders" draft={{ provisioning: null } as ReplicationTaskConfig} setDraft={() => {}} />
            </DraftProvider>
          </QueryClientProvider>
        </ModuleProvider>
      </MemoryRouter>,
    )
  })
  await settle(60)
}

describe('Apply on the Designer\'s Provisioning tab', () => {
  beforeEach(() => vi.stubGlobal('fetch', fakeConsole()))
  afterEach(() => { act(() => root.unmount()); host.remove(); vi.unstubAllGlobals() })

  it('warns before Apply and shows the run\'s warning once queued', async () => {
    await mount()
    expect(q('provisioning-reads-production')?.textContent).toBe('!before provision')
    expect(q('provisioning-warning')).toBeNull()
    await act(async () => { q('provisioning-apply')!.click() })
    await settle()
    expect(q('provisioning-warning')?.textContent).toBe('!after provision')
  })

  it('runs the dry run first, shows its statements, and applies only those once the person approved them', async () => {
    await mount()
    await act(async () => { q('provisioning-apply')!.click() })
    await settle()
    // the dry run plans on the Runner with the read login; nothing is applied yet
    expect(started).toEqual([{ task: 'provision', inputs: { replication: 'orders', mapping: 'orders', action: 'CreateTargetTable', steps: '', repo_dir: 'repo' }, dryRun: true }])
    expect(q('provisioning-statements')?.textContent).toBe(STATEMENTS)
    const apply = q('provisioning-apply-approved') as HTMLButtonElement
    expect(apply.disabled).toBe(true)
    await act(async () => { (q('provisioning-approve') as HTMLInputElement).click() })
    expect(apply.disabled).toBe(false)
    await act(async () => { apply.click() })
    await settle()
    // the run carries the statements the person read, which the console signs; the task runs exactly those
    expect(started.length).toBe(2)
    expect(started[1]).toEqual({ task: 'provision', inputs: started[0]!.inputs, statements: STATEMENTS })
    expect(q('provisioning-approval')).toBeNull()
    expect(q('wsp-prov-run-result')?.getAttribute('data-outcome')).toBe('succeeded')
  })
})
