// @vitest-environment happy-dom
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { MemoryRouter } from 'react-router-dom'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ModuleProvider, PRODUCT } from '@dbdatakit/shell'
import { DraftProvider, SecretsPanel } from '@dbdatakit/workspace'
import { ParameterForm } from './components/ParameterForm'

;(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true

/** A draft with three references: two `secret:` passwords and an SFTP key in the Runner's environment. */
const FILES: Record<string, string> = {
  'config/connections/source-db.yaml': 'schema: connection/1\nname: source-db\nauth:\n  password_secret: secret:dbdatakit:sync:connection:source-db\n',
  'config/connections/target-db.yaml': 'schema: connection/1\nname: target-db\nauth:\n  password_secret: secret:dbdatakit:sync:connection:target-db\n',
  'config/connections/files.yaml': 'schema: connection/2\nkind: sftp\nname: files\nsign_in: { method: key, key_secret: "env:SFTP_KEY" }\n',
  'README.md': 'password_secret: secret:only-in-the-readme\n',
}

/** The console in memory: the Workspace's files through its relay, the project's deploy to the Runner `r-1`, and the Runner's overview, which holds the source's password only. */
function fakeConsole() {
  const asked: string[] = []
  const reply = (body: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }))
  const fetcher = vi.fn((input: RequestInfo | URL) => {
    const url = new URL(String(input), 'http://localhost')
    const path = decodeURIComponent(url.pathname)
    asked.push(path)
    const draft = '/relay/ws-1/api/v1/workspaces/plant/drafts/ws/projects/plant/files'
    if (path === draft) return reply({ files: Object.entries(FILES).map(([p, t]) => ({ path: p, size: t.length })), truncated: false, max_file_bytes: 1048576 })
    if (path.startsWith(draft + '/')) {
      const file = path.slice(draft.length + 1)
      return FILES[file] !== undefined ? reply({ path: file, content: FILES[file] }) : reply({ error: 'no file' }, 404)
    }
    if (path === '/api/deploys') {
      return reply({ deploys: [{
        id: 'd-1', workspace_server: 'ws-1', workspace: 'plant', project: 'plant', draft: 'ws', build: 'b1', item: 'plant', kind: 'sync', target: 'r-1', target_name: 'runners-eu', product: 'runner', route: 'x',
        name: 'plant', channel: 'prod', version: 4, mode: 'serve', signature: null, deployed_by: 'ana', deployed_at: '2026-11-24T10:00:00Z', outcome: 'ok', error: null, tasks: ['orders'],
      }] })
    }
    if (path === '/relay/r-1/api/v1/secrets/overview') {
      return reply({
        product: typeof PRODUCT.runner, provider: 'runner-store',
        secrets: [{ name: 'dbdatakit:sync:connection:source-db', reference: 'secret:dbdatakit:sync:connection:source-db', updated: null, used_by: ['plant/orders'] }],
        references: [
          { reference: 'secret:dbdatakit:sync:connection:source-db', kind: 'secret', status: 'present', used_by: ['plant/orders'] },
          { reference: 'secret:dbdatakit:sync:connection:target-db', kind: 'secret', status: 'missing', used_by: ['plant/orders'] },
          { reference: 'env:SFTP_KEY', kind: 'env', status: 'outside', used_by: ['plant/orders'] },
        ],
        missing: ['secret:dbdatakit:sync:connection:target-db'], unused: [],
      })
    }
    return reply({ error: `no ${path}` }, 404)
  })
  return { asked, fetcher }
}

let root: Root
let host: HTMLDivElement
const settle = async (n = 20) => { for (let i = 0; i < n; i++) await act(async () => { await new Promise((r) => setTimeout(r, 5)) }) }
const all = (sel: string) => [...host.querySelectorAll(sel)] as HTMLElement[]

async function mount(node: React.ReactNode, inDraft = true) {
  host = document.createElement('div')
  document.body.appendChild(host)
  root = createRoot(host)
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  await act(async () => {
    root.render(
      <MemoryRouter>
        <ModuleProvider info={{ basePath: '/servers/ws-1', apiBase: '/relay/ws-1' }}>
          <QueryClientProvider client={client}>
            {inDraft ? <DraftProvider project="plant" id="ws" kind="sync" canEdit>{node}</DraftProvider> : node}
          </QueryClientProvider>
        </ModuleProvider>
      </MemoryRouter>,
    )
  })
  await settle()
}

describe('the secrets of a project\'s connections', () => {
  let server: ReturnType<typeof fakeConsole>
  beforeEach(() => { server = fakeConsole(); vi.stubGlobal('fetch', server.fetcher) })
  afterEach(() => { act(() => root.unmount()); host.remove(); vi.unstubAllGlobals() })

  it('the Secrets tab shows each of the three references with where it is bound and whether the Runner holds it, read from the Runner through the console', async () => {
    await mount(<SecretsPanel />)
    const rows = all('[data-testid="wsp-secret"]')
    expect(rows.map((r) => [r.dataset.reference, r.dataset.state])).toEqual([
      ['secret:dbdatakit:sync:connection:target-db', 'missing'],
      ['env:SFTP_KEY', 'outside'],
      ['secret:dbdatakit:sync:connection:source-db', 'present'],
    ])
    expect(rows[0]!.querySelector('[data-testid="wsp-secret-places"]')!.textContent).toContain('config/connections/target-db.yaml:4')
    expect(rows[0]!.querySelector('[data-testid="wsp-secret-binding"]')!.textContent).toBe('runners-eu, plant in prod: bound for plant/orders; missing on the Runner')
    expect(rows[2]!.querySelector('[data-testid="wsp-secret-binding"]')!.textContent).toBe('runners-eu, plant in prod: bound for plant/orders; held by the Runner')
    // a reference in the README is not a definition's
    expect(host.textContent).not.toContain('only-in-the-readme')
    // the Runner was asked through the console, never the Workspace server
    expect(server.asked).toContain('/relay/r-1/api/v1/secrets/overview')
    expect(server.asked.filter((p) => p.startsWith('/relay/ws-1/') && p.includes('secret'))).toEqual([])
  })

  it('a Secret parameter offers the draft\'s secret: references with their state, and another can still be typed', async () => {
    let values: Record<string, string> = {}
    await mount(<ParameterForm parameters={[{ name: 'Password', type: 'Secret' }]} values={values} onChange={(v) => { values = v }} testIdPrefix="p" />)
    const input = host.querySelector('[data-testid="p-Password"]') as HTMLInputElement
    expect(input.getAttribute('list')).toBe('p-Password-choices')
    const options = [...host.querySelectorAll('#p-Password-choices option')] as HTMLOptionElement[]
    expect(options.map((o) => [o.value, o.getAttribute('label')])).toEqual([
      ['secret:dbdatakit:sync:connection:target-db', 'missing on the Runner'],
      ['secret:dbdatakit:sync:connection:source-db', 'held by the Runner'],
    ])
  })

  it('outside a draft the Secret parameter is the plain input it was', async () => {
    await mount(<ParameterForm parameters={[{ name: 'Password', type: 'Secret' }]} values={{}} onChange={() => {}} testIdPrefix="p" />, false)
    expect(host.querySelector('[data-testid="p-Password"]')).not.toBeNull()
    expect(host.querySelector('#p-Password-choices')).toBeNull()
    expect(server.asked).toEqual([])
  })
})
