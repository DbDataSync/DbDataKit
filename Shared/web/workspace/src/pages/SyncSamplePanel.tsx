import { useState } from 'react'
import { useMutation } from '@tanstack/react-query'
import { GridView } from '@dbdatakit/data-grid'
import { ErrorBanner } from '@dbdatakit/shell'
import { workspaceApi, type SyncSampleResult } from '../api'
import { sampleGrid } from './StoreSamplePanel'

/** The replications of a sync draft, by their folder under `config/replications/`, from the draft's paths. */
export function replicationsOf(paths: readonly string[]): string[] {
  const names = new Set<string>()
  for (const path of paths) {
    const m = /^config\/replications\/([^/]+)\/task\.yaml$/.exec(path)
    if (m) names.add(m[1])
  }
  return [...names].sort()
}

/**
 * The Sample tab of a sync project: for one replication, fills each source table its mappings read (typed by the draft's `catalog-cache.yaml`) from
 * `samples/<schema>/<table>.sql` or `.yaml`, or by the generator, with a seed and a scale, runs the replication on those rows with no database, and shows
 * the first rows of each source table and of each target table in the shared grid.
 * Design: Shared/src/DbDataKit.SampleData/README.md#sync-projects
 */
export function SyncSamplePanel({ project, id, paths }: { project: string; id: string; paths: readonly string[] }) {
  const replications = replicationsOf(paths)
  const [replication, setReplication] = useState(replications[0] ?? '')
  const [seed, setSeed] = useState('1')
  const [scale, setScale] = useState('100')
  const run = useMutation({ mutationFn: () => workspaceApi.syncSample(project, id, { replication, seed: Number(seed), scale: Number(scale), limit: 50 }) })
  const seedOk = /^-?\d+$/.test(seed.trim())
  const scaleOk = /^\d+$/.test(scale.trim()) && Number(scale) >= 1 && Number(scale) <= 10000
  if (replications.length === 0) return <div className="empty" data-testid="wsp-sync-sample-none">The draft has no replication yet.</div>
  return (
    <div data-testid="wsp-sync-sample">
      <form className="row" style={{ gap: 8, marginBottom: 10, flexWrap: 'wrap' }} onSubmit={(e) => { e.preventDefault(); if (seedOk && scaleOk && replication) run.mutate() }}>
        <label className="hint">Replication{' '}
          <select className="input mono" value={replication} onChange={(e) => setReplication(e.target.value)} data-testid="wsp-sync-sample-replication">
            {replications.map((r) => <option key={r} value={r}>{r}</option>)}
          </select>
        </label>
        <label className="hint">Seed <input className="input mono" style={{ width: 80 }} value={seed} onChange={(e) => setSeed(e.target.value)} data-testid="wsp-sample-seed" /></label>
        <label className="hint">Scale <input className="input mono" style={{ width: 80 }} value={scale} onChange={(e) => setScale(e.target.value)} data-testid="wsp-sample-scale" /></label>
        <button type="submit" className="btn" disabled={!seedOk || !scaleOk || !replication || run.isPending} data-testid="wsp-sample-run">{run.isPending ? 'Running...' : 'Sample'}</button>
        <span className="hint">Fills each source table the replication reads, typed by the catalog cache, from its sample query or table file, generates rows for a table with neither, and runs the replication on them. No database is opened and nothing in the draft changes.</span>
      </form>
      <ErrorBanner error={run.error} />
      {run.data && <SyncSampleView result={run.data} />}
    </div>
  )
}

/** A replication's sample: why it stopped, or each source table's rows, and the mappings with no table to fill. */
export function SyncSampleView({ result }: { result: SyncSampleResult }) {
  return (
    <div data-testid="wsp-sync-sample-result" data-seed={result.seed}>
      {!result.ok && <div className="error" data-testid="wsp-sample-error">{result.error}</div>}
      {result.ok && result.tables.length === 0 && <div className="empty" data-testid="wsp-sample-none">No mapping of {result.replication} reads a table.</div>}
      {result.tables.map((table) => {
        const { columns, rows } = sampleGrid(table)
        return (
          <section key={table.table} data-testid="wsp-sample-entity" data-table={table.table} style={{ marginBottom: 16 }}>
            <h4 className="mono" style={{ margin: '6px 0' }}>{table.table}</h4>
            <div className="hint">
              {table.count} row{table.count === 1 ? '' : 's'}, {table.file ? `from ${table.file}` : 'generated from its columns'}{table.count > rows.length ? `; the first ${rows.length} shown` : ''}.
              {' '}Read on {table.connection} by {table.mappings.join(', ')}.
            </div>
            <GridView columns={columns} rows={rows} offset={0} limit={rows.length} prefix="wsp-sample" />
          </section>
        )
      })}
      {result.runError && <div className="error" data-testid="wsp-sync-run-error">The replication did not run on the sample rows: {result.runError}</div>}
      {result.targets.length > 0 && <h3 style={{ margin: '14px 0 4px' }}>Target rows</h3>}
      {result.targets.map((target) => {
        const { columns, rows } = sampleGrid(target)
        return (
          <section key={`${target.connection}/${target.table}`} data-testid="wsp-sync-target" data-table={target.table} style={{ marginBottom: 16 }}>
            <h4 className="mono" style={{ margin: '6px 0' }}>{target.table}</h4>
            <div className="hint">
              {target.count} row{target.count === 1 ? '' : 's'} after the run{target.count > rows.length ? `; the first ${rows.length} shown` : ''}.
              {target.connection && ` Written on ${target.connection}`}{target.connection && ` by ${target.mappings.join(', ')}.`}
            </div>
            {target.errors.map((e) => <div key={e} className="error" data-testid="wsp-sync-target-error">{e}</div>)}
            {target.notes.map((n) => <div key={n} className="hint" data-testid="wsp-sync-target-note">{n}</div>)}
            {columns.length > 0 && <GridView columns={columns} rows={rows} offset={0} limit={rows.length} prefix="wsp-sync-target" />}
          </section>
        )
      })}
      {result.skipped.length > 0 && (
        <ul className="hint" data-testid="wsp-sync-sample-skipped">
          {result.skipped.map((s) => <li key={s}>Not sampled: {s}</li>)}
        </ul>
      )}
    </div>
  )
}
