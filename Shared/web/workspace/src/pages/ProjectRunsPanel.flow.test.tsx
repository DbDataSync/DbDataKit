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
