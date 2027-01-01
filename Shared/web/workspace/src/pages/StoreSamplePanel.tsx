import { useState } from 'react'
import { useMutation } from '@tanstack/react-query'
import { GridView, kindOfType, type GridColumn, type GridRow } from '@dbdatakit/data-grid'
import { ErrorBanner } from '@dbdatakit/shell'
import { workspaceApi, type EntitySample, type StoreSampleResult } from '../api'

/** An entity's sample as the shared grid's columns and rows; the row's id is its place, as two sample rows may share no key at all. */
export function sampleGrid(entity: Pick<EntitySample, 'columns' | 'rows'>): { columns: GridColumn[]; rows: GridRow[] } {
  const columns = entity.columns.map((c): GridColumn => ({ name: c.name, kind: kindOfType(c.type), type: c.type, nullable: c.nullable }))
  const rows = entity.rows.map((row, i): GridRow => ({ id: String(i), key: String(i), values: Object.fromEntries(entity.columns.map((c, j) => [c.name, row[j] ?? null])) }))
  return { columns, rows }
}

/** Where an entity's rows came from, in words. */
export function sampleSource(entity: EntitySample): string {
  return entity.file ? `from ${entity.file}` : 'generated from its attributes'
}

/**
 * The Sample tab of a store project: runs the draft's sample data (each entity's `samples/<model>/<entity>.sql` or `.yaml`, the generator for an entity
 * with neither) with a seed and a scale, offline, and shows each entity's first rows in the shared grid. The same seed shows the same rows.
 * Design: Shared/src/DbDataKit.SampleData/README.md#store-models
 */
export function StoreSamplePanel({ project, id }: { project: string; id: string }) {
  const [seed, setSeed] = useState('1')
  const [scale, setScale] = useState('100')
  const run = useMutation({ mutationFn: () => workspaceApi.storeSample(project, id, { seed: Number(seed), scale: Number(scale), limit: 50 }) })
  const seedOk = /^-?\d+$/.test(seed.trim())
  const scaleOk = /^\d+$/.test(scale.trim()) && Number(scale) >= 1 && Number(scale) <= 10000
  return (
    <div data-testid="wsp-store-sample">
      <form className="row" style={{ gap: 8, marginBottom: 10, flexWrap: 'wrap' }} onSubmit={(e) => { e.preventDefault(); if (seedOk && scaleOk) run.mutate() }}>
        <label className="hint">Seed <input className="input mono" style={{ width: 80 }} value={seed} onChange={(e) => setSeed(e.target.value)} data-testid="wsp-sample-seed" /></label>
        <label className="hint">Scale <input className="input mono" style={{ width: 80 }} value={scale} onChange={(e) => setScale(e.target.value)} data-testid="wsp-sample-scale" /></label>
        <button type="submit" className="btn" disabled={!seedOk || !scaleOk || run.isPending} data-testid="wsp-sample-run">{run.isPending ? 'Running...' : 'Sample'}</button>
        <span className="hint">Runs the draft's sample queries and table files, and generates rows for an entity with neither. Nothing is written.</span>
      </form>
      <ErrorBanner error={run.error} />
      {run.data && <StoreSampleView result={run.data} />}
    </div>
  )
}

/** A sample run's answer: why it stopped, or each entity's rows. */
export function StoreSampleView({ result }: { result: StoreSampleResult }) {
  if (!result.ok) return <div className="error" data-testid="wsp-sample-error">{result.error}</div>
  if (result.entities.length === 0) return <div className="empty" data-testid="wsp-sample-none">The draft has no model with an entity that loads.</div>
  return (
    <div data-testid="wsp-sample-result" data-seed={result.seed}>
      {result.entities.map((entity) => {
        const { columns, rows } = sampleGrid(entity)
        return (
          <section key={entity.table} data-testid="wsp-sample-entity" data-table={entity.table} style={{ marginBottom: 16 }}>
            <h4 className="mono" style={{ margin: '6px 0' }}>{entity.table}</h4>
            <div className="hint">{entity.count} row{entity.count === 1 ? '' : 's'}, {sampleSource(entity)}{entity.count > rows.length ? `; the first ${rows.length} shown` : ''}.</div>
            <GridView columns={columns} rows={rows} offset={0} limit={rows.length} prefix="wsp-sample" />
          </section>
        )
      })}
    </div>
  )
}
