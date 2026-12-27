// @vitest-environment happy-dom
import { afterEach, describe, expect, it } from 'vitest'
import { parseYaml } from '@dbdatakit/shell'
import { buildSchemaSet } from '../buildSchemas'
import { click, current, leave, mountOn, one, type, unmount } from '../formHarness'
import { BuildFileEditor } from '../pages/BuildFilePanel'
import type { LiveCheck } from '../useLiveCheck'
import { newQueryOf, pasteQueries } from './savedQueries'

const idle: LiveCheck = { diagnostics: [], checkedText: null, running: false, failed: null }
const FILE = [
  '# the sales model', 'version: "0.3"', 'name: sales', 'dimensions:', '  customers:', '    attributes:',
  '      region: {type: string, bindings: {warehouse: {table: marts.dim_customer, column: region}}}',
  'measures:', '  orders.net_revenue: {type: number, source: warehouse, agg: sum, of: {table: marts.fct_orders, column: amount}}', '',
].join('\n')

const queriesOf = () => (parseYaml(current.text).value as { queries: Record<string, Record<string, unknown>> }).queries
const show = (text = FILE) => mountOn(text, (t, onText) => <BuildFileEditor path="semantic/sales.yml" text={t} onText={onText} readOnly={false} live={idle} />)

afterEach(unmount)

describe('the queries of a semantic file, as a form', () => {
  it('adds a query the schema accepts, with a list parameter, and keeps the file as it was', async () => {
    await show()
    await click('form-add-queries')
    await type('wsp-query-new-name', 'by_region')
    await click('wsp-query-new')
    expect(queriesOf()).toEqual({ by_region: { sql: 'SELECT MEASURE(orders.net_revenue) FROM sales' } })
    await type('wsp-query-by_region-sql', 'SELECT customers.region, MEASURE(orders.net_revenue)\nFROM sales\nWHERE customers.region IN (:regions)\n')
    await type('wsp-query-by_region-newparam', 'regions')
    await click('wsp-query-by_region-addparam')
    await type('wsp-param-by_region-regions-for', 'customers.region')
    await click('wsp-param-by_region-regions-many')
    await type('wsp-query-by_region-description', 'Revenue by region')
    expect(queriesOf().by_region).toEqual({
      sql: 'SELECT customers.region, MEASURE(orders.net_revenue)\nFROM sales\nWHERE customers.region IN (:regions)',
      parameters: { regions: { for: 'customers.region', many: true } },
      description: 'Revenue by region',
    })
    expect(buildSchemaSet.problems('semantic.schema.json', parseYaml(current.text).value)).toEqual([])
    expect(current.text.startsWith('# the sales model\n')).toBe(true)
  })

  it('renames a query and a parameter in place, switches to a request and removes', async () => {
    await show(FILE + 'queries:\n  a:\n    sql: SELECT 1\n    parameters:\n      p: {type: integer, default: 3}\n  b: {sql: SELECT 2}\n')
    await type('wsp-query-a-name', 'first')
    await leave('wsp-query-a-name')
    expect(Object.keys(queriesOf())).toEqual(['first', 'b'])
    await type('wsp-param-first-p-name', 'q')
    await leave('wsp-param-first-p-name')
    expect(queriesOf().first.parameters).toEqual({ q: { type: 'integer', default: 3 } })
    await type('wsp-param-first-q-default', '7')
    expect(queriesOf().first.parameters).toEqual({ q: { type: 'integer', default: 7 } })
    await type('wsp-query-b-kind', 'request')
    expect(queriesOf().b).toEqual({ request: { spec_version: '0.3', kind: 'query', query: {} } })
    await type('wsp-query-b-request', 'kind: query\nquery: {measures: [orders.net_revenue]}')
    expect(queriesOf().b.request).toEqual({ kind: 'query', query: { measures: ['orders.net_revenue'] } })
    await click('wsp-query-b-remove')
    expect(Object.keys(queriesOf())).toEqual(['first'])
  })

  it('adds the text a Gateway offers as Promote to the model, and refuses a name that is taken', async () => {
    const promoted = 'queries:\n  revenue_by_region:\n    description: "Net revenue by region"\n    sql: |-\n      SELECT customers.region\n      FROM sales\n    parameters: {"quarter":{"type":"string"}}\n'
    await show(FILE + 'queries: {}\n')
    await type('wsp-query-paste', promoted)
    await click('wsp-query-paste-add')
    expect(queriesOf().revenue_by_region).toEqual({ description: 'Net revenue by region', sql: 'SELECT customers.region\nFROM sales', parameters: { quarter: { type: 'string' } } })
    await type('wsp-query-paste', promoted)
    await click('wsp-query-paste-add')
    expect(one('wsp-query-paste-why')!.textContent).toContain("already has a query 'revenue_by_region'")
    await type('wsp-query-new-name', 'Bad Name')
    expect((one('wsp-query-new') as HTMLButtonElement).disabled).toBe(true)
  })

  it('says why a pasted text is not a query, and starts a query with no measure as SELECT', () => {
    expect(pasteQueries(FILE, 'a: [')).toHaveProperty('problem')
    expect(pasteQueries(FILE, 'queries: {x: {description: d}}')).toEqual({ problem: "'x' has neither `sql` nor `request`." })
    expect(newQueryOf('name: x\n')).toEqual({ sql: 'SELECT' })
  })
})
