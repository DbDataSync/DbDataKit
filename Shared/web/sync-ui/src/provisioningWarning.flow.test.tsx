// @vitest-environment happy-dom
// The Designer's Provisioning tab shows the Runner's "reads production" warning before Apply, and the one the run call answers with.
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

/** The console and the Workspace server in memory: a staged version, a plan with one table to create, and a run that warns. */
function fakeConsole() {
  const reply = (body: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }))
  return vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = new URL(String(input), 'http://localhost')
    const path = decodeURIComponent(url.pathname)
    if (path === '/api/deploys') return reply({ deploys: [{ id: 'd-1', target: 'r-1', target_name: 'runners-eu', product: 'runner', name: 'plant', channel: 'test', version: 4, mode: 'stage', outcome: 'ok', tasks: ['provision'] }] })
    if (path === '/api/deploys/d-1/production-read-warning') return reply({ warning: `before ${url.searchParams.get('task')}` })
    if (path === '/api/deploys/d-1/runs' && init?.method === 'POST') return reply({ run: { run_id: 'run-1', warning: 'after provision' } })
    if (path === '/api/deploys/d-1/runs/run-1') return reply({ run: { id: 'run-1', task: 'provision', outcome: 'succeeded', started: '', finished: 'now', version: '4', failure: null, steps: [] } })
    if (path.endsWith('/provisioning-plan')) {
      return reply({ ok: true, diagnostics: [], data: { replication: 'orders', cache_generated_at: null, cache_server: null, mappings: [{ mapping: 'orders', source: null, target: { connection: 'dw', table: 'dbo.orders' }, source_plan: null, excluded: null, target_plan: { action: 'CreateTargetTable', state: 'missing', steps: [{ title: 'Create', command_text: 'CREATE TABLE x', rationale: null, scope: 'table' }], warnings: [] } }] } })
    }
    if (path.endsWith('/files')) return reply({ files: [], truncated: false, max_file_bytes: 1 })
    return reply({ error: `no ${path}` }, 404)
  })
}

let root: Root
let host: HTMLDivElement
const settle = async (n = 20) => { for (let i = 0; i < n; i++) await act(async () => { await new Promise((r) => setTimeout(r, 5)) }) }
const q = (id: string) => host.querySelector(`[data-testid="${id}"]`) as HTMLElement | null

describe('Apply on the Designer\'s Provisioning tab', () => {
  beforeEach(() => vi.stubGlobal('fetch', fakeConsole()))
  afterEach(() => { act(() => root.unmount()); host.remove(); vi.unstubAllGlobals() })

  it('warns before Apply and shows the run\'s warning once queued', async () => {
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
    expect(q('provisioning-reads-production')?.textContent).toBe('!before provision')
    expect(q('provisioning-warning')).toBeNull()
    await act(async () => { q('provisioning-apply')!.click() })
    await settle()
    expect(q('provisioning-warning')?.textContent).toBe('!after provision')
  })
})
