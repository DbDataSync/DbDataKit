import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { SyncSampleView, replicationsOf } from './pages/SyncSamplePanel'
import type { SyncSampleTable, SyncSampleTarget } from './api'

const orders: SyncSampleTable = {
  table: 'dbo.orders', file: null, count: 20, connection: 'crm', mappings: ['orders'],
  columns: [{ name: 'id', type: 'INTEGER', nullable: false }, { name: 'status', type: 'VARCHAR', nullable: true }],
  rows: [['1', 'open'], ['2', null]],
}

describe('a sync project\'s sample source tables', () => {
  it('are offered per replication, from the draft\'s task files', () => {
    expect(replicationsOf(['config/replications/sales/task.yaml', 'config/replications/orders/task.yaml', 'config/replications/orders/table-mappings/orders.yaml', 'catalog-cache.yaml']))
      .toEqual(['orders', 'sales'])
  })

  it('show each table with where its rows came from, its connection and the mappings that read it', () => {
    const html = renderToStaticMarkup(<SyncSampleView result={{ ok: true, error: null, seed: 7, scale: 20, replication: 'orders', skipped: ['open: it reads a query, not a table.'], tables: [orders], targets: [], runError: null }} />)
    expect(html).toContain('20 rows, generated from its columns; the first 2 shown.')
    expect(html).toContain('Read on crm by orders.')
    expect(html).toContain('Not sampled: open: it reads a query, not a table.')
    expect(html).toContain('data-seed="7"')
  })

  it('show why a run stopped, such as a draft with no catalog cache', () => {
    const html = renderToStaticMarkup(<SyncSampleView result={{ ok: false, error: 'The draft has no catalog-cache.yaml, and sample source tables are typed by it.', seed: 1, scale: 100, replication: 'orders', skipped: [], tables: [], targets: [], runError: null }} />)
    expect(html).toContain('data-testid="wsp-sample-error"')
    expect(html).toContain('catalog-cache.yaml')
  })

  it('show each target table after the run, with what was left out and why a pass failed', () => {
    const target: SyncSampleTarget = {
      table: 'public.orders', connection: 'dw', mappings: ['orders'], count: 2,
      columns: [{ name: 'order_id', type: 'INTEGER', nullable: true }], rows: [['1'], ['2']],
      notes: ['orders: the source filter is not applied.'], errors: ['orders: the pass failed.'],
    }
    const html = renderToStaticMarkup(<SyncSampleView result={{ ok: true, error: null, seed: 1, scale: 100, replication: 'orders', skipped: [], tables: [orders], targets: [target], runError: null }} />)
    expect(html).toContain('Target rows')
    expect(html).toContain('2 rows after the run.')
    expect(html).toContain('Written on dw by orders.')
    expect(html).toContain('orders: the source filter is not applied.')
    expect(html).toContain('orders: the pass failed.')
  })

  it('say why the replication did not run', () => {
    const html = renderToStaticMarkup(<SyncSampleView result={{ ok: true, error: null, seed: 1, scale: 100, replication: 'orders', skipped: [], tables: [orders], targets: [], runError: 'No reader.' }} />)
    expect(html).toContain('The replication did not run on the sample rows: No reader.')
  })
})
