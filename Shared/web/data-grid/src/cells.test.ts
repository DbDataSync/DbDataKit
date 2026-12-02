import { describe, expect, it } from 'vitest'
import { checkCell, gridProblems, inputKind, kindOfType, parseCell, type GridColumn } from './cells'

const col = (kind: GridColumn['kind'], over: Partial<GridColumn> = {}): GridColumn => ({ name: 'c', kind, ...over })

describe('what the text of a cell means', () => {
  it('empty is no value, numbers are numbers, and nonsense says what it should be', () => {
    expect(parseCell(col('decimal'), '')).toEqual({ ok: true, value: null })
    expect(parseCell(col('decimal'), ' 12.5 ')).toEqual({ ok: true, value: 12.5 })
    expect(parseCell(col('decimal'), '0x10')).toEqual({ ok: false, message: 'A number.' })
    expect(parseCell(col('int64'), '1.5')).toEqual({ ok: false, message: 'A whole number.' })
    expect(parseCell(col('int64'), '-42')).toEqual({ ok: true, value: -42 })
  })

  it('a date is a real day written as YYYY-MM-DD', () => {
    expect(parseCell(col('date'), '2024-02-29')).toEqual({ ok: true, value: '2024-02-29' })
    expect(parseCell(col('date'), '2023-02-29')).toEqual({ ok: false, message: 'A date as YYYY-MM-DD.' })
    expect(parseCell(col('date'), '31/12/2024')).toEqual({ ok: false, message: 'A date as YYYY-MM-DD.' })
  })

  it('a time, a timestamp, a boolean and a GUID', () => {
    expect(parseCell(col('time'), '08:30').ok).toBe(true)
    expect(parseCell(col('time'), '25:00').ok).toBe(false)
    expect(parseCell(col('timestamp'), '2024-05-01 08:30:00')).toEqual({ ok: true, value: new Date('2024-05-01T08:30:00').toISOString() })
    expect(parseCell(col('timestamp'), 'May 1st').ok).toBe(false)
    expect(parseCell(col('boolean'), 'Yes')).toEqual({ ok: true, value: true })
    expect(parseCell(col('boolean'), '0')).toEqual({ ok: true, value: false })
    expect(parseCell(col('boolean'), 'maybe')).toEqual({ ok: false, message: 'true or false.' })
    expect(parseCell(col('guid'), '3f2504e0-4f89-11d3-9a0c-0305e82c3301').ok).toBe(true)
    expect(parseCell(col('guid'), 'abc').ok).toBe(false)
  })

  it('a column with no known type takes any text', () => {
    expect(parseCell(col('unknown'), 'anything at all')).toEqual({ ok: true, value: 'anything at all' })
  })
})

describe('the check of a cell in its column', () => {
  it('NULL is a problem only where the column takes none', () => {
    expect(checkCell(col('string'), null)).toBeNull()
    expect(checkCell(col('string', { nullable: false }), null)).toContain('takes no NULL')
    expect(checkCell(col('string', { key: true }), '')).toContain('key column')
  })

  it('a column with a list takes only its values', () => {
    expect(checkCell(col('string', { allowed: ['open', 'shipped'] }), 'lost')).toBe('One of open, shipped.')
    expect(checkCell(col('string', { allowed: ['open', 'shipped'] }), 'open')).toBeNull()
  })

  it('a key repeated in a later row is flagged on that row', () => {
    const columns = [col('int64', { name: 'id', key: true }), col('string', { name: 'name' })]
    const problems = gridProblems(columns, [['1', 'a'], ['2', 'b'], ['1', 'c']])
    expect([...problems.entries()]).toEqual([['2:0', 'Row 1 has the same key.']])
  })
})

it('a type as written gives the kind of its column', () => {
  expect(kindOfType('BIGINT')).toBe('int64')
  expect(kindOfType('DECIMAL(14, 2)')).toBe('decimal')
  expect(kindOfType('timestamp with time zone')).toBe('timestamp')
  expect(kindOfType('date')).toBe('date')
  expect(kindOfType('string')).toBe('string')
  expect(kindOfType('integer')).toBe('int64')
  expect(kindOfType('number')).toBe('double')
  expect(kindOfType('datetime')).toBe('timestamp')
  expect(kindOfType('GEOMETRY')).toBe('unknown')
  expect(kindOfType(null)).toBe('unknown')
})

it('the input a form uses follows the kind', () => {
  expect(inputKind(col('date'))).toBe('date')
  expect(inputKind(col('string', { length: 40 }))).toBe('text')
  expect(inputKind(col('string'))).toBe('textarea')
  expect(inputKind(col('int32', { allowed: ['1'] }))).toBe('select')
})
