// @vitest-environment happy-dom
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { MemoryRouter } from 'react-router-dom'
import { ModuleProvider } from '@dbdatakit/shell'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { SeedsResult, SeedTableInfo } from '../api'
import { DraftProvider } from '../draft'
import { guardLine, seedFilesOf, seedGrid, seedPathOf, seedTemplate, SeedsPanel } from './SeedsPanel'

;(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true

const territory: SeedTableInfo = { table: 'mdm.territory', columns: [{ name: 'code', type: 'VARCHAR', nullable: false }, { name: 'name', type: 'VARCHAR', nullable: false }], key: ['code'], connections: [], seed: null }

describe('the seeds of a draft', () => {
  it('lists the seed files by their table, and leaves out the data files, the macros and the delete guards', () => {
    expect(seedFilesOf(['seeds/ref/country.sql', 'seeds/mdm/territory.yaml', 'seeds/macros.sql', 'seeds/delete-guards.yaml', 'seeds/files/country.csv', 'seeds/files/x.yaml', 'samples/mdm/territory.yaml', 'models/mdm.yaml']))
      .toEqual([{ table: 'mdm.territory', file: 'seeds/mdm/territory.yaml' }, { table: 'ref.country', file: 'seeds/ref/country.sql' }])
  })
  it('writes a new seed where the loader reads it, as rows to fill in the grid or as a query that returns the columns', () => {
    expect(seedPathOf('mdm.territory', 'yaml')).toBe('seeds/mdm/territory.yaml')
    expect(seedPathOf('ref.country', 'sql')).toBe('seeds/ref/country.sql')
    expect(seedTemplate(territory, 'yaml')).toBe('columns: [code, name]\nrows: []\n')
    expect(seedTemplate(territory, 'sql')).toContain('SELECT NULL AS code, NULL AS name')
  })
  it('says a seed\'s delete guard in words', () => {
    expect(guardLine({ set: false, mode: 'ratio', max_ratio: 0.5 })).toBe('a load may delete at most 50% of its rows (the default)')
    expect(guardLine({ set: true, mode: 'ratio', max_ratio: 0.2 })).toBe('a load may delete at most 20% of its rows (seeds/delete-guards.yaml)')
    expect(guardLine({ set: true, mode: 'none', max_ratio: null })).toContain('no delete guard')
  })
  it('puts a seed\'s first rows in the shared grid, NULL kept', () => {
    const { columns, rows } = seedGrid({ table: 'mdm.territory', file: 'seeds/mdm/territory.yaml', count: 2, columns: territory.columns, key: ['code'], connections: [], guard: { set: false, mode: 'ratio', max_ratio: 0.5 }, rows: [['EU', 'Europe'], ['NA', null]] })
    expect(columns.map((c) => c.name)).toEqual(['code', 'name'])
    expect(rows[1]!.values).toEqual({ code: 'NA', name: null })
  })
})

/** The Workspace server through the relay, in memory: a draft with a model and one seed; each test has a project of its own, as the module's query cache is shared. */
function fakeWorkspace(kind: 'store' | 'build', project: string) {
  const files = new Map<string, string>([['models/mdm.yaml', 'name: mdm\n'], ['seeds/mdm/territory.yaml', 'columns: [code, name]\nrows:\n  - [EU, Europe]\n']])
  const asked: string[] = []
  const reply = (body: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }))
  const answer = (): SeedsResult => ({
    kind, ok: true, errors: [], warnings: [],
    tables: [{ ...territory, seed: 'seeds/mdm/territory.yaml' }, { table: 'mdm.region', columns: [{ name: 'id', type: 'INTEGER', nullable: false }], key: ['id'], connections: [], seed: files.has('seeds/mdm/region.yaml') ? 'seeds/mdm/region.yaml' : null }],
    seeds: [{ table: 'mdm.territory', file: 'seeds/mdm/territory.yaml', count: 1, columns: territory.columns, key: ['code'], connections: kind === 'build' ? ['warehouse'] : [], guard: { set: false, mode: 'ratio', max_ratio: 0.5 }, rows: [['EU', 'Europe']] }],
  })
  const fetcher = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const path = decodeURIComponent(new URL(String(input), 'http://localhost').pathname)
    asked.push(`${init?.method ?? 'GET'} ${path}`)
    const draft = `/relay/ws-1/api/v1/workspaces/${project}/drafts/ws`
    if (path === `${draft}/projects/${project}/files`) return reply({ files: [...files.keys()].sort().map((p) => ({ path: p, size: 1 })), truncated: false, max_file_bytes: 1 })
    if (path === `${draft}/projects/${project}/seeds`) return reply(answer())
    if (path.startsWith(`${draft}/projects/${project}/files/`) && init?.method === 'PUT') {
      const p = path.slice(`${draft}/projects/${project}/files/`.length)
      files.set(p, (JSON.parse(String(init.body)) as { content: string }).content)
      return reply({ path: p, created: true, size: 1 })
    }
    if (path === `${draft}/projects/${project}/check`) return reply({ kind, ok: true, diagnostics: [] })
    if (path === `${draft}/changes`) return reply({ changes: [], uncommitted: true })
    if (path === '/api/instances') return reply([])
    return reply({ error: `no ${path}` }, 404)
  })
  return { files, asked, fetcher }
}

let root: Root
let host: HTMLDivElement
const opened: string[] = []
const settle = async () => { for (let i = 0; i < 15; i++) await act(async () => { await new Promise((r) => setTimeout(r, 5)) }) }
const q = (sel: string) => host.querySelector(sel) as HTMLElement | null
const click = async (sel: string) => { const el = q(sel); if (!el) throw new Error(`no ${sel} in ${host.innerHTML.slice(0, 3000)}`); await act(async () => { el.click() }); await settle() }

async function mount(kind: 'store' | 'build', project: string) {
  host = document.createElement('div')
  document.body.appendChild(host)
  root = createRoot(host)
  await act(async () => {
    root.render(
      <MemoryRouter>
        <ModuleProvider info={{ basePath: '/servers/ws-1', apiBase: '/relay/ws-1' }}>
          <DraftProvider project={project} id="ws" kind={kind} canEdit>
            <SeedsPanel project={project} id="ws" kind={kind} canWrite onOpen={(p) => opened.push(p)} />
          </DraftProvider>
        </ModuleProvider>
      </MemoryRouter>,
    )
  })
  await settle()
}

describe('the Seeds tab', () => {
  let server: ReturnType<typeof fakeWorkspace>
  afterEach(() => { act(() => root.unmount()); host.remove(); vi.unstubAllGlobals(); opened.length = 0 })

  describe('of a store draft', () => {
    it('runs the seeds when it opens and shows each seed with its rows and guard, and the deploy\'s dry run below', async () => {
      server = fakeWorkspace('store', 'mdm-shown')
      vi.stubGlobal('fetch', server.fetcher)
      await mount('store', 'mdm-shown')
      expect(server.asked).toContain('POST /relay/ws-1/api/v1/workspaces/mdm-shown/drafts/ws/projects/mdm-shown/seeds')
      const seed = q('[data-testid="wsp-seed"][data-table="mdm.territory"]')!
      expect(seed.textContent).toContain('1 row, key code')
      expect(seed.textContent).toContain('at most 50% of its rows (the default)')
      expect(q('[data-testid="wsp-seeds-list"]')?.dataset.ran).toBe('true')
      expect(q('[data-testid="wsp-deploy"]')).not.toBeNull()
      expect(q('[data-testid="wsp-contract"]')).toBeNull()
      await click('[data-testid="wsp-seed-open"]')
      expect(opened).toEqual(['seeds/mdm/territory.yaml'])
    })

    it('adds a seed for a table that has none, writes its columns into the draft and opens it', async () => {
      server = fakeWorkspace('store', 'mdm-added')
      vi.stubGlobal('fetch', server.fetcher)
      await mount('store', 'mdm-added')
      expect((q('[data-testid="wsp-seed-add-table"]') as HTMLSelectElement).value).toBe('mdm.region')
      await click('[data-testid="wsp-seed-add-create"]')
      expect(server.files.get('seeds/mdm/region.yaml')).toBe('columns: [id]\nrows: []\n')
      expect(opened).toEqual(['seeds/mdm/region.yaml'])
      // the seeds ran again, and now every table has one
      expect(server.asked.filter((a) => a.endsWith('/seeds'))).toHaveLength(2)
      expect(q('[data-testid="wsp-seed-add-none"]')).not.toBeNull()
    })
  })

  it('of a build draft names the connections a seed loads on and says where the count of a load comes from', async () => {
    server = fakeWorkspace('build', 'shop')
    vi.stubGlobal('fetch', server.fetcher)
    await mount('build', 'shop')
    expect(q('[data-testid="wsp-seed"]')!.textContent).toContain('loaded on warehouse')
    expect(q('[data-testid="wsp-seeds-plan-build"]')?.textContent).toContain('operations package')
    expect(q('[data-testid="wsp-deploy"]')).toBeNull()
  })
})
