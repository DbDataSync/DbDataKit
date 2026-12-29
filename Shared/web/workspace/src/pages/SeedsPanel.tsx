import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { GridView, kindOfType, type GridColumn, type GridRow } from '@dbdatakit/data-grid'
import { ErrorBanner } from '@dbdatakit/shell'
import { workspaceApi, type SeedGuard, type SeedPreview, type SeedsResult, type SeedTableInfo } from '../api'
import { filesKey, findingsKey, useDraft } from '../draft'
import { StoreDeployPanel } from './StoreDeployPanel'
import { PROJECT_KIND } from '../projectKinds'

/** The cache key of a draft's seeds as the Workspace ran them. */
export const seedsKey = (project: string, id: string) => ['workspace', 'seeds', project, id] as const

/** A seed file of a draft: `seeds/<schema>/<table>.sql` or `.yaml`, and the table it fills (`schema.table`); `seeds/files/`, `macros.sql` and `delete-guards.yaml` are no seed. */
export interface SeedFile { table: string; file: string }

/** The seeds of a draft by its file list, in order of their table. */
export function seedFilesOf(paths: readonly string[]): SeedFile[] {
  return paths
    .map((file) => ({ file, m: /^seeds\/([^/]+)\/([^/]+)\.(sql|ya?ml)$/i.exec(file) }))
    .filter(({ m }) => !!m && m[1] !== 'files')
    .map(({ file, m }) => ({ table: `${m![1]}.${m![2]}`, file }))
    .sort((a, b) => a.table.localeCompare(b.table) || a.file.localeCompare(b.file))
}

/** Where a new seed of a table goes: its rows as a table file, or a query. */
export const seedPathOf = (table: string, form: 'yaml' | 'sql'): string => {
  const dot = table.indexOf('.')
  return `seeds/${table.slice(0, dot)}/${table.slice(dot + 1)}.${form}`
}

/** The first text of a new seed: a table file that names the table's columns and has no row yet, or a query that returns them. */
export function seedTemplate(table: SeedTableInfo, form: 'yaml' | 'sql'): string {
  const names = table.columns.map((c) => c.name)
  if (form === 'yaml') return `columns: [${names.join(', ')}]\nrows: []\n`
  return `-- the rows of ${table.table}: every column of the table, one row per key (${table.key.join(', ')})\nSELECT ${names.map((n) => `NULL AS ${n}`).join(', ')}\nWHERE false\n`
}

/** A guard in words. */
export function guardLine(guard: SeedGuard): string {
  if (guard.mode === 'none') return 'no delete guard (seeds/delete-guards.yaml)'
  const share = `${Math.round((guard.max_ratio ?? 0.5) * 100)}%`
  return guard.set ? `a load may delete at most ${share} of its rows (seeds/delete-guards.yaml)` : `a load may delete at most ${share} of its rows (the default)`
}

/** A seed's first rows as the shared grid's columns and rows; the row's id is its place. */
export function seedGrid(seed: SeedPreview): { columns: GridColumn[]; rows: GridRow[] } {
  const columns = seed.columns.map((c): GridColumn => ({ name: c.name, kind: kindOfType(c.type), type: c.type, nullable: c.nullable }))
  const rows = seed.rows.map((row, i): GridRow => ({ id: String(i), key: String(i), values: Object.fromEntries(seed.columns.map((c, j) => [c.name, row[j] ?? null])) }))
  return { columns, rows }
}

/** One seed's section: its table and file, where it loads, its guard, its row count and its first rows in the grid; the file opens in Files' editor. */
function SeedSection({ file, preview, onOpen }: { file: SeedFile; preview: SeedPreview | undefined; onOpen: (path: string) => void }) {
  const grid = preview ? seedGrid(preview) : null
  return (
    <section data-testid="wsp-seed" data-table={file.table} data-file={file.file} style={{ marginBottom: 14 }}>
      <div className="row" style={{ gap: 8, alignItems: 'baseline', flexWrap: 'wrap' }}>
        <h4 className="mono" style={{ margin: '6px 0' }}>{file.table}</h4>
        <button type="button" className="btn-link mono" data-testid="wsp-seed-open" onClick={() => onOpen(file.file)}>{file.file}</button>
      </div>
      {preview
        ? (
          <>
            <div className="hint" data-testid="wsp-seed-summary">
              {preview.count} row{preview.count === 1 ? '' : 's'}, key {preview.key.join(', ')}{preview.connections.length > 0 ? `, loaded on ${preview.connections.join(', ')}` : ''}; {guardLine(preview.guard)}{preview.count > preview.rows.length ? `. The first ${preview.rows.length} shown.` : '.'}
            </div>
            <GridView columns={grid!.columns} rows={grid!.rows} offset={0} limit={grid!.rows.length} prefix="wsp-seed" />
          </>
        )
        : <div className="hint" data-testid="wsp-seed-not-run">Not run: see the message above, or press Preview.</div>}
    </section>
  )
}

/** Adds a seed for a table of the model that has none: its file is written into the draft (a table file to fill in the grid, or a query) and opens in Files. */
function AddSeed({ tables, busy, onAdd }: { tables: SeedTableInfo[]; busy: boolean; onAdd: (path: string, text: string) => void }) {
  const free = tables.filter((t) => t.seed === null && t.key.length > 0).sort((a, b) => a.table.localeCompare(b.table))
  const [chosen, setChosen] = useState('')
  const [form, setForm] = useState<'yaml' | 'sql'>('yaml')
  const table = free.find((t) => t.table === chosen) ?? free[0]
  if (free.length === 0) return <div className="hint" data-testid="wsp-seed-add-none">Every table of the model with a key has a seed.</div>
  return (
    <form className="row" style={{ gap: 8, flexWrap: 'wrap', alignItems: 'center' }} data-testid="wsp-seed-add" onSubmit={(e) => { e.preventDefault(); if (table) onAdd(seedPathOf(table.table, form), seedTemplate(table, form)) }}>
      <span className="hint">New seed of</span>
      <select className="input mono" aria-label="Table" value={table?.table ?? ''} onChange={(e) => setChosen(e.target.value)} data-testid="wsp-seed-add-table">
        {free.map((t) => <option key={t.table} value={t.table}>{t.table}</option>)}
      </select>
      <select className="input" aria-label="Form" value={form} onChange={(e) => setForm(e.target.value as 'yaml' | 'sql')} data-testid="wsp-seed-add-form">
        <option value="yaml">its rows, in the grid (.yaml)</option>
        <option value="sql">a query (.sql)</option>
      </select>
      <button type="submit" className="btn" disabled={busy || !table} data-testid="wsp-seed-add-create">Add seed</button>
    </form>
  )
}

/**
 * The Seeds tab of a build or store project: the draft's seeds (`seeds/<schema>/<table>.sql` or `.yaml`), each with its table, where it loads, its delete guard and its first rows,
 * run in the Workspace server as a deploy runs them (**Preview**; the saved files, nothing written, no target opened), a form that adds a seed for a table of the model, and what a
 * deploy would load against a channel: for a store project the dry run of a model's task deploy on a Runner, through the console as the person.
 * Design: DbDataWorkspace/README.md#a-projects-seeds
 */
export function SeedsPanel({ project, id, kind, canWrite, onOpen }: { project: string; id: string; kind: typeof PROJECT_KIND.build | typeof PROJECT_KIND.store; canWrite: boolean; onOpen: (path: string) => void }) {
  const draft = useDraft()
  const client = useQueryClient()
  const files = seedFilesOf(draft.paths)
  const unsaved = draft.dirtyPaths.filter((p) => p.startsWith('seeds/')).length
  // the seeds run when the tab opens, so the tables and rows are there without a click; Preview runs them again
  const preview = useQuery({ queryKey: seedsKey(project, id), queryFn: () => workspaceApi.seeds(project, id), staleTime: Infinity, retry: false })
  const add = useMutation({
    mutationFn: async ({ path, text }: { path: string; text: string }) => { await workspaceApi.writeFile(project, id, path, text); return path },
    onSuccess: async (path) => {
      await client.invalidateQueries({ queryKey: filesKey(project, id) })
      await client.invalidateQueries({ queryKey: ['workspace', 'changes', project, id] })
      await client.invalidateQueries({ queryKey: findingsKey(project, id) })
      await client.invalidateQueries({ queryKey: seedsKey(project, id) })
      onOpen(path)
    },
  })
  const result: SeedsResult | undefined = preview.data
  const byTable = new Map((result?.seeds ?? []).map((s) => [s.table.toLowerCase(), s]))
  return (
    <div data-testid="wsp-seeds" data-kind={kind}>
      <div className="hint" style={{ marginBottom: 6 }}>
        The rows of reference tables this project keeps and every deploy loads, the same in each channel: after a load, a seed's table holds exactly its rows (new keys inserted, changed rows updated, other keys deleted).
        {kind === PROJECT_KIND.store ? ' A seed is seeds/<model>/<entity>.yaml or .sql, for an entity of the model.' : ' A seed fills a mapped model, seeds/<schema>/<table>.yaml or .sql, on the connections the model is on.'}
      </div>
      <div className="row" style={{ gap: 8, alignItems: 'center', flexWrap: 'wrap', marginBottom: 8 }}>
        <button type="button" className="btn" disabled={preview.isFetching} data-testid="wsp-seeds-preview" onClick={() => void preview.refetch()}>{preview.isFetching ? 'Running...' : 'Preview'}</button>
        <span className="hint">Runs the seeds as a deploy would, on the saved files; nothing is written and no database is opened.{unsaved > 0 ? ` ${unsaved} unsaved edit${unsaved === 1 ? '' : 's'} under seeds/ ${unsaved === 1 ? 'is' : 'are'} left out until saved.` : ''}</span>
      </div>
      <ErrorBanner error={preview.error ?? add.error} />
      {result && result.errors.map((e, i) => <div key={i} className="error" data-testid="wsp-seeds-error">{e}</div>)}
      {result && result.warnings.map((w, i) => <div key={i} className="hint" data-testid="wsp-seeds-warning">{w}</div>)}
      {files.length === 0
        ? <div className="empty" data-testid="wsp-seeds-none">No seed yet.</div>
        : <div data-testid="wsp-seeds-list" data-ran={result ? String(result.ok) : undefined}>{files.map((f) => <SeedSection key={f.file} file={f} preview={byTable.get(f.table.toLowerCase())} onOpen={onOpen} />)}</div>}
      {canWrite && result && <AddSeed tables={result.tables} busy={add.isPending} onAdd={(path, text) => add.mutate({ path, text })} />}

      <h4 style={{ margin: '18px 0 6px' }}>What a deploy would load</h4>
      {kind === PROJECT_KIND.store
        ? <StoreDeployPanel project={project} id={id} paths={draft.paths} seedsOnly />
        : (
          <div className="hint" data-testid="wsp-seeds-plan-build">
            A build project's seeds are loaded by the task seeds of its operations package, with the connection's write login on the Runner; a dry run of it counts each seed's inserts, updates and deletes against that connection. This Workspace does not build the operations package yet, so the count is not offered here.
          </div>
        )}
    </div>
  )
}
