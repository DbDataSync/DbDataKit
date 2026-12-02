import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { editorKindOf, tableFileOf } from '../editors'
import { buildModelColumns, buildModelPathOf } from '../tableModel'
import { TableFileView } from './TableFilePanel'

const model = ['name: staging.customers', 'kind: mapped', 'grain: [customer_id]', 'columns:', '  - {name: customer_id, type: BIGINT, nullable: false}', '  - {name: name, type: VARCHAR}', '  - {name: joined_on, type: DATE}', ''].join('\n')

describe('which files open in the grid', () => {
  it('a sample of a build, store or sync project and a seed of a build or store project', () => {
    expect(editorKindOf('build', 'samples/staging/customers.yaml')).toBe('table-file')
    expect(editorKindOf('build', 'seeds/ref/country.yml')).toBe('table-file')
    expect(editorKindOf('store', 'seeds/mdm/customer.yaml')).toBe('table-file')
    expect(editorKindOf('sync', 'samples/sales/orders.yaml')).toBe('table-file')
    expect(editorKindOf('sync', 'seeds/sales/orders.yaml')).toBeNull()
    expect(editorKindOf('app', 'samples/sales/orders.yaml')).toBeNull()
    expect(tableFileOf('build', 'samples/staging/customers.yaml')).toEqual({ folder: 'samples', table: 'staging.customers' })
  })

  it('never a data file, a query or the macros', () => {
    expect(editorKindOf('build', 'samples/files/products.yaml')).toBeNull()
    expect(editorKindOf('build', 'samples/staging/customers.sql')).toBeNull()
    expect(editorKindOf('build', 'samples/macros.sql')).toBeNull()
  })
})

describe('the model that types a table file', () => {
  it('is the build model file of the table, nested or dotted', () => {
    expect(buildModelPathOf('staging.customers', ['models/staging/customers.yml'])).toBe('models/staging/customers.yml')
    expect(buildModelPathOf('staging.customers', ['models/staging.customers.yml'])).toBe('models/staging.customers.yml')
    expect(buildModelPathOf('staging.customers', ['models/staging/orders.yml'])).toBeNull()
  })

  it('gives each declared column its kind, the grain as the key and NOT NULL', () => {
    expect(buildModelColumns(model)).toEqual([
      { name: 'customer_id', kind: 'int64', type: 'BIGINT', nullable: false, key: true },
      { name: 'name', kind: 'string', type: 'VARCHAR', nullable: true, key: false },
      { name: 'joined_on', kind: 'date', type: 'DATE', nullable: true, key: false },
    ])
    expect(buildModelColumns('name: staging.customers\n')).toBeNull()
  })
})

describe('the table file editor', () => {
  const view = (over: Partial<Parameters<typeof TableFileView>[0]> = {}) => renderToStaticMarkup(
    <TableFileView path="samples/staging/customers.yaml" table="staging.customers" folder="samples" text={'columns: [customer_id, name, joined_on]\nrows:\n  - [1, Ada, 2024-13-01]\n'}
      onText={() => {}} readOnly={false} modelPath="models/staging/customers.yml" modelText={model} mode="grid" onMode={() => {}} {...over} />,
  )

  it('shows the rows in the grid, typed by the model, with a bad date flagged', () => {
    const html = view()
    expect(html).toContain('data-testid="dg-edit"')
    expect(html).toContain('models/staging/customers.yml')
    expect(html).toContain('data-problem="A date as YYYY-MM-DD."')
  })

  it('without a model, says the file types its columns, and the YAML is one click away', () => {
    expect(view({ modelPath: null, modelText: null, folder: 'seeds' })).toContain('No model of the project declares the columns')
    expect(view({ mode: 'yaml' })).toContain('data-testid="wsp-yaml"')
  })
})
