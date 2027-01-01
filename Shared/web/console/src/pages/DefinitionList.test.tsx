import type { LineageGraphDoc } from '@dbdatakit/visuals'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import type { LineageDefinition } from '../api'
import { definitionsFor, deploymentOf, tableLabel } from '../lineage'
import { DefinitionList } from './DefinitionList'

const staging = 'postgres://pg01/dwh.staging.orders'
const fct = 'postgres://pg01/dwh.mart.fct_orders'
const source = 'sqlserver://erp/erp.dbo.orders'
const graph: LineageGraphDoc = {
  nodes: [source, staging, fct].map((id) => ({ id, kind: 'dataset', name: id.slice(id.indexOf('.') + 1), unknown_upstream: false })),
  edges: [],
}

const copy: LineageDefinition = {
  id: 'dbdatakit://main~prod/sync-mapping/erp-copy/erp/orders', project: 'erp-copy', kind: 'sync-mapping', name: 'erp/orders',
  reads: { [source]: { columns: ['order_id', 'amount'] } },
  writes: { [staging]: { columns: { order_id: 'bigint', amount: 'numeric(18,2)' }, key: ['order_id'] } },
  reports: { job: 'erp', expected_every: '15m' },
}
const model: LineageDefinition = {
  id: 'dbdatakit://main~prod/build-model/sales-dw/fct_orders', project: 'sales-dw', kind: 'build-model', name: 'fct_orders',
  reads: { [staging]: { columns: ['order_id'] } }, writes: { [fct]: { columns: { order_id: 'bigint' }, key: ['order_id'] } }, reports: {},
}

const render = (selected: string | null) => renderToStaticMarkup(<DefinitionList graph={graph} definitions={[copy, model]} selected={selected} onSelect={() => {}} />)

describe('the nodes on the Lineage page', () => {
  it('lists each node with what it reads and writes', () => {
    const html = render(null)
    expect(html).toContain('erp-copy / erp/orders')
    expect(html).toContain('sales-dw / fct_orders')
    expect(html).toContain('order_id, amount')
    expect(html).toContain('amount numeric(18,2)')
    expect(html).toContain('key order_id')
    expect(html).toContain('main~prod · job erp · expected every 15m')
    expect(html.match(/lineage-definition-read/g)).toHaveLength(2)
    expect(html.match(/lineage-definition-write/g)).toHaveLength(2)
  })

  it('lists only the nodes of the table selected: the one that writes it and the one that reads it', () => {
    expect(definitionsFor([copy, model], staging)).toEqual([copy, model])
    expect(definitionsFor([copy, model], fct)).toEqual([model])
    expect(render(fct)).not.toContain('erp-copy / erp/orders')
    expect(render('somewhere')).toContain('No node reads or writes it.')
  })

  it('draws nothing when no server sends a node', () => {
    expect(renderToStaticMarkup(<DefinitionList graph={graph} definitions={[]} selected={null} onSelect={() => {}} />)).toBe('')
  })

  it('reads the deployment from the id and names a table by its node', () => {
    expect(deploymentOf(copy)).toBe('main~prod')
    expect(tableLabel(graph, staging)).toBe('staging.orders')
    expect(tableLabel(graph, 'dbdatakit://main~prod/entity-model/model-people/people')).toBe('people')
  })
})
