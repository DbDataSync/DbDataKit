import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { SyncSampleView, replicationsOf } from './pages/SyncSamplePanel'
import type { SyncSampleTable } from './api'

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
    const html = renderToStaticMarkup(<SyncSampleView result={{ ok: true, error: null, seed: 7, scale: 20, replication: 'orders', skipped: ['open: it reads a query, not a table.'], tables: [orders] }} />)
    expect(html).toContain('20 rows, generated from its columns; the first 2 shown.')
    expect(html).toContain('Read on crm by orders.')
    expect(html).toContain('Not sampled: open: it reads a query, not a table.')
    expect(html).toContain('data-seed="7"')
  })

  it('show why a run stopped, such as a draft with no catalog cache', () => {
    const html = renderToStaticMarkup(<SyncSampleView result={{ ok: false, error: 'The draft has no catalog-cache.yaml, and sample source tables are typed by it.', seed: 1, scale: 100, replication: 'orders', skipped: [], tables: [] }} />)
    expect(html).toContain('data-testid="wsp-sample-error"')
    expect(html).toContain('catalog-cache.yaml')
  })
})
