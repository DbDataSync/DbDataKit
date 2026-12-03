import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { StoreSampleView, sampleGrid, sampleSource } from './pages/StoreSamplePanel'
import type { EntitySample } from './api'

const customer: EntitySample = {
  table: 'mdm.customer', file: null, count: 20,
  columns: [{ name: 'id', type: 'INTEGER', nullable: false }, { name: 'name', type: 'VARCHAR', nullable: true }],
  rows: [['1', 'Ada'], ['2', null]],
}

describe('a store project\'s sample rows', () => {
  it('are the shared grid\'s columns and rows, a row\'s id its place', () => {
    const { columns, rows } = sampleGrid(customer)
    expect(columns.map((c) => [c.name, c.kind, c.nullable])).toEqual([['id', 'int64', false], ['name', 'string', true]])
    expect(rows).toEqual([{ id: '0', key: '0', values: { id: '1', name: 'Ada' } }, { id: '1', key: '1', values: { id: '2', name: null } }])
  })

  it('say where they came from and how many are shown', () => {
    expect(sampleSource(customer)).toBe('generated from its attributes')
    expect(sampleSource({ ...customer, file: 'samples/mdm/customer.yaml' })).toBe('from samples/mdm/customer.yaml')
    const html = renderToStaticMarkup(<StoreSampleView result={{ ok: true, error: null, seed: 7, scale: 20, entities: [customer] }} />)
    expect(html).toContain('20 rows, generated from its attributes; the first 2 shown.')
    expect(html).toContain('data-seed="7"')
  })

  it('show why a run stopped instead of rows', () => {
    const html = renderToStaticMarkup(<StoreSampleView result={{ ok: false, error: 'samples/mdm/territory.yaml, line 3: the row has 1 value.', seed: 1, scale: 100, entities: [] }} />)
    expect(html).toContain('data-testid="wsp-sample-error"')
    expect(html).toContain('line 3')
  })
})
