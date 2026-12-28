// @vitest-environment happy-dom
import { afterEach, describe, expect, it } from 'vitest'
import { parseYaml } from '@dbdatakit/shell'
import { nextId, semanticTargets, storeTargets } from './accessEditor'
import { buildSchemaSet } from './buildSchemas'
import { click, current, leave, mountOn, one, type, unmount } from './formHarness'
import { BuildFileEditor } from './pages/BuildFilePanel'
import { StoreModelEditor } from './pages/StoreModelPanel'
import type { LiveCheck } from './useLiveCheck'

const idle: LiveCheck = { diagnostics: [], checkedText: null, running: false, failed: null }
const SEMANTIC = [
  'version: "0.3"', 'name: sales', 'dimensions:', '  customers:', '    attributes:',
  '      region: {type: string, bindings: {default: {table: marts.dim_customer, column: region}}}',
  'measures:', '  sales.net: {type: number, source: default, agg: sum, of: {table: marts.fct_sales, column: amount}}', '',
].join('\n')
const STORE = ['schemaVersion: 2', 'name: mdm', 'storage: {connection: mdm_sql}', 'entities:', '  customer:', '    key: [id]', '    attributes:', '      id: {type: INT, required: true}', '      region: {type: VARCHAR(10)}', ''].join('\n')

const accessOf = () => (parseYaml(current.text).value as { access: Record<string, unknown> }).access

afterEach(unmount)

describe('the access section as a form', () => {
  it('reads what a file offers a rule to name', () => {
    const semantic = semanticTargets(SEMANTIC)
    expect(semantic.datasets).toEqual(['marts.dim_customer', 'marts.fct_sales'])
    expect(semantic.columns('marts.fct_sales')).toEqual(['amount'])
    const store = storeTargets(STORE)
    expect(store.datasets).toEqual(['customer'])
    expect(store.columns('customer')).toEqual(['id', 'region'])
    expect(nextId({ row: [{ groups: [{ id: 'group1', rules: [{ id: 'rule1' }] }] }] }, 'rule')).toBe('rule2')
  })

  it('writes row and column rules into a semantic file that the schema accepts, and reads them back', async () => {
    await mountOn(SEMANTIC, (text, onText) => <BuildFileEditor path="semantic/sales.yml" text={text} onText={onText} readOnly={false} live={idle} />)
    await click('form-add-access')
    await click('wsp-access-addrow')
    await type('wsp-access-row-0-group-0-rule-0-table', 'marts.dim_region_rules')
    await type('wsp-access-row-0-group-0-rule-0-subject', 'person_group')
    await type('wsp-access-row-0-group-0-rule-0-newpair', 'region')
    await click('wsp-access-row-0-group-0-rule-0-addpair')
    await type('wsp-access-row-0-group-0-rule-0-pair-region', 'region_code')
    await click('wsp-access-addcolumn')
    await type('wsp-access-column-0-subject', 'analysts')
    await type('wsp-access-column-0-column', 'region')
    await type('wsp-access-column-0-treatment', 'mask')
    await type('wsp-access-column-0-mask', 'hash')
    expect(accessOf()).toEqual({
      row: [{ dataset: 'marts.dim_customer', groups: [{ id: 'group1', rules: [{ id: 'rule1', effect: 'include', table: 'marts.dim_region_rules', subject: 'person_group', columns: { region: 'region_code' } }] }] }],
      columns: [{ subject: 'analysts', dataset: 'marts.dim_customer', column: 'region', treatment: 'mask', mask: 'hash' }],
    })
    expect(buildSchemaSet.problems('semantic.schema.json', parseYaml(current.text).value)).toEqual([])
    // a treatment other than mask drops the mask, and a rule is removed where it is
    await type('wsp-access-column-0-treatment', 'hide')
    expect((accessOf().columns as object[])[0]).not.toHaveProperty('mask')
    await type('wsp-access-row-0-group-0-rule-0-pair-region-name', 'country')
    await leave('wsp-access-row-0-group-0-rule-0-pair-region-name')
    expect(current.text).toContain('country: region_code')
    await click('wsp-access-row-0-remove')
    await click('wsp-access-column-0-remove')
    expect(accessOf()).toEqual({ row: [], columns: [] })
  })

  it('edits the access section of a Store model, offering its entities and attributes, and leaves the rest of the file alone', async () => {
    await mountOn(STORE + 'access:\n  columns:\n    - {subject: analysts, dataset: customer, column: region, treatment: null}   # as written\n', (text, onText) => <StoreModelEditor path="models/mdm.yaml" text={text} onText={onText} readOnly={false} live={idle} />)
    expect((one('wsp-access-column-0-treatment') as HTMLSelectElement).value).toBe('null')
    await type('wsp-access-column-0-column', 'id')
    expect(current.text).toContain('column: id, treatment: null}   # as written')
    expect(current.text.startsWith(STORE)).toBe(true)
    expect(one('wsp-access')!.querySelector('datalist#wsp-access-datasets')!.innerHTML).toContain('customer')
  })
})
