// @vitest-environment happy-dom
import { act, useEffect, useRef } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { MemoryRouter } from 'react-router-dom'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { CodeEditorProps } from '@dbdatakit/shell'
import { WorkspaceModule } from './WorkspaceModule'

;(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true

// Monaco does not run here. The stand-in keeps what Monaco does that matters to the frame: a value set from outside (`setValue`) is reported through
// `onChange` as a change of the content, just as a keystroke is.
vi.mock('@dbdatakit/shell', async (importOriginal) => {
  const shell = await importOriginal<typeof import('@dbdatakit/shell')>()
  function CodeEditor({ value, onChange, testId }: CodeEditorProps) {
    const held = useRef(value)
    const report = useRef(onChange)
    report.current = onChange
    useEffect(() => { if (held.current !== value) { held.current = value; report.current(value) } }, [value])
    return <textarea data-testid={testId} value={value} onChange={(e) => { held.current = e.target.value; onChange(e.target.value) }} />
  }
  return { ...shell, CodeEditor }
})

/**
 * A Workspace server in memory hosting one project of a kind the editor has no code for: the server says which of its files are forms and gives
 * the schemas, as a kind added by the recipe does (`DbDataWorkspace/README.md`, "Adding a kind of project").
 */
function fakeServer() {
  const files: Record<string, string> = { 'checklist.yaml': 'name: opening\nitems:\n  - unlock the doors\n', 'notes.yaml': 'free: text\n' }
  const checklist = {
    name: 'checklist', title: 'Checklist', description: 'A list of steps.', buildable: false, produces: true, templates: [],
    publishes: [{ product: 'gateway', what: 'definition', description: 'The checklist.', definition: 'checklist' }],
    files: [{ pattern: 'checklist.yaml', schema: 'checklist.schema.json', kind: 'checklist' }],
    schemas: { 'checklist.schema.json': { type: 'object', properties: { name: { type: 'string', description: 'The name of the checklist, as the Gateway lists it.' }, items: { type: 'array', items: { type: 'string' } } } } },
  }
  const reply = (body: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }))
  const fetcher = vi.fn((input: RequestInfo | URL) => {
    const path = decodeURIComponent(new URL(String(input), 'http://localhost').pathname)
    if (path === '/api/auth/status') return reply({ authenticated: true, role: 'admin', name: 'ana' })
    if (path === '/api/v1/project-kinds') return reply({ kinds: [checklist] })
    if (path === '/api/v1/workspaces') return reply({ projects: [{ id: 'opening', kind: 'checklist', title: null, created: '', drafts: 1 }] })
    const m = /^\/api\/v1\/workspaces\/([^/]+)\/drafts(?:\/([^/]+)(?:\/projects\/[^/]+)?(?:\/(.*))?)?$/.exec(path)
    if (!m) return reply({ error: 'no' }, 404)
    const [, project, id, rest] = m
    if (!id) return reply({ drafts: [{ id: 'ws-a', project, name: 'edit', branch: 'workspace/edit', base: 'abc', created: '', owner: 'ana', mine: true }] })
    if (rest === 'files') return reply({ files: Object.keys(files).sort().map((p) => ({ path: p, size: files[p].length })), truncated: false, max_file_bytes: 1 })
    if (rest?.startsWith('files/')) { const p = rest.slice('files/'.length); return p in files ? reply({ path: p, content: files[p] }) : reply({ error: 'none' }, 404) }
    if (rest === 'check') return reply({ kind: 'checklist', ok: true, diagnostics: [] })
    if (rest === 'changes') return reply({ changes: [], uncommitted: false })
    if (rest === 'history') return reply({ commits: [] })
    if (rest === 'events') return reply({ events: [] })
    return reply({ error: 'no' }, 404)
  })
  return { fetcher }
}

let root: Root
let host: HTMLDivElement

async function mount(at: string) {
  host = document.createElement('div')
  document.body.appendChild(host)
  root = createRoot(host)
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  await act(async () => {
    root.render(<QueryClientProvider client={client}><MemoryRouter initialEntries={[at]}><WorkspaceModule /></MemoryRouter></QueryClientProvider>)
  })
  for (let i = 0; i < 10; i++) await act(async () => { await new Promise((r) => setTimeout(r, 5)) })
}
const q = (sel: string) => host.querySelector(sel) as HTMLElement | null

describe('a file of a kind added by the recipe', () => {
  beforeEach(() => { vi.stubGlobal('fetch', fakeServer().fetcher) })
  afterEach(() => { if (root) act(() => root.unmount()); host?.remove(); vi.unstubAllGlobals() })

  it('opens as the form of the schema the server gives for it', async () => {
    await mount('/opening/opening/ws-a/files/checklist.yaml')
    await vi.waitFor(() => expect(q('[data-testid="wsp-structured"]')).not.toBeNull())
    expect(q('[data-testid="wsp-structured"]')!.dataset.kindPath).toBe('checklist.yaml')
    expect(q('[data-testid="wsp-structured-summary"]')!.textContent).toBe('A Checklist checklist')
    expect(q('[data-testid="wsp-form"]')!.textContent).toContain('The name of the checklist, as the Gateway lists it.')
  })

  it('opens a file the kind has no form for as text', async () => {
    await mount('/opening/opening/ws-a/files/notes.yaml')
    await vi.waitFor(() => expect((q('[data-testid="wsp-code"]') as HTMLTextAreaElement | null)?.value).toBe('free: text\n'))
    expect(q('[data-testid="wsp-structured"]')).toBeNull()
  })
})
