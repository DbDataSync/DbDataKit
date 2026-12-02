import { describe, expect, it } from 'vitest'
import { readTableFile, tableFileColumns, writeTableFile } from './tableFile'

const orders = [
  '# samples/sales/orders.yaml',
  'columns: [order_id, customer_id, status]',
  'rows:',
  '  - [1, 10, shipped]',
  '  - [2, 10, ~]',
  'hints:',
  '  customer_id: {references: sales.customers, per_parent: [1, 20]}',
  '  status: {values: [shipped, open, cancelled], weights: [80, 15, 5]}',
  '',
].join('\n')

describe('reading a table file', () => {
  it('reads the columns, the rows as text and NULL, and sees the hints', () => {
    const { file, problems } = readTableFile(orders)
    expect(problems).toEqual([])
    expect(file!.columns.map((c) => c.name)).toEqual(['order_id', 'customer_id', 'status'])
    expect(file!.rows).toEqual([['1', '10', 'shipped'], ['2', '10', null]])
    expect(file!.hints).toBe(true)
  })

  it('reads values as the reader of the format does: plain null words are NULL, quoted ones are text, numbers keep their text', () => {
    const { file } = readTableFile('columns: [a, b, c, d]\nrows:\n  - [null, "null", 01234, NULL]\n  - [~, "", 1.50, x]\n')
    expect(file!.rows).toEqual([[null, 'null', '01234', null], [null, '', '1.50', 'x']])
  })

  it('reads typed columns of a table with no model', () => {
    const { file } = readTableFile('columns:\n  - {name: territory, type: string, key: true}\n  - {name: opened, type: date, nullable: false}\nrows: []\n')
    expect(file!.columns).toEqual([{ name: 'territory', type: 'string', nullable: true, key: true }, { name: 'opened', type: 'date', nullable: false, key: false }])
    const { columns } = tableFileColumns(file!)
    expect(columns.map((c) => [c.kind, c.key, c.nullable])).toEqual([['string', true, false], ['date', false, false]])
  })

  it('an empty file is a new one, and text that is no table file says why', () => {
    expect(readTableFile('')).toEqual({ file: { columns: [], rows: null, hints: false }, problems: [] })
    expect(readTableFile('- 1\n- 2\n').problems[0]).toContain('mapping')
    expect(readTableFile('columns: [a]\nrows: [1, 2]\n').problems[0]).toContain('a row is a list')
    expect(readTableFile('columns: [a\n').file).toBeNull()
  })

  it('a row of the wrong length is named with its line and filled out with NULL', () => {
    const { file, problems } = readTableFile('columns: [a, b]\nrows:\n  - [1]\n')
    expect(problems).toEqual(['line 3: the row has 1 value(s) and `columns` names 2; a row gives every column, `null` where it has no value.'])
    expect(file!.rows).toEqual([['1', null]])
  })
})

describe('writing a table file', () => {
  it('replaces the rows, one line each, and keeps the hints and the comment', () => {
    const text = writeTableFile(orders, [['1', '10', 'shipped'], ['3', null, 'open, late']])
    expect(text).toContain('# samples/sales/orders.yaml')
    expect(text).toContain('  - [1, 10, shipped]')
    expect(text).toContain('  - [3, null, "open, late"]')
    expect(text).toContain('per_parent: [1, 20]')
    expect(readTableFile(text).file!.rows).toEqual([['1', '10', 'shipped'], ['3', null, 'open, late']])
  })

  it('quotes a text the reader would take for NULL, and round trips awkward text', () => {
    const rows = [['null', '', '~'], [' padded ', 'a: b', '[x]'], ['#hash', '01234', 'it\'s']]
    const text = writeTableFile('columns: [a, b, c]\n', rows)
    expect(text).toContain('["null", "", "~"]')
    expect(readTableFile(text).file!.rows).toEqual(rows)
  })

  it('a new file gets the columns and the rows', () => {
    const text = writeTableFile('', [[null, null]], ['code', 'name'])
    expect(text).toBe('columns: [code, name]\nrows:\n  - [null, null]\n')
  })
})

describe('the columns of the grid', () => {
  it('come from the model when it has the table, and a column the model lacks is named', () => {
    const { file } = readTableFile('columns: [order_id, placed_on, colour]\nrows: []\n')
    const model = [{ name: 'order_id', kind: 'int64' as const, type: 'BIGINT', nullable: false, key: true }, { name: 'placed_on', kind: 'date' as const, type: 'DATE' }]
    const { columns, problems } = tableFileColumns(file!, model)
    expect(columns.map((c) => [c.name, c.kind, c.key ?? false])).toEqual([['order_id', 'int64', true], ['placed_on', 'date', false], ['colour', 'unknown', false]])
    expect(problems).toEqual(['`colour` is not a column of the table\'s model.'])
  })
})
