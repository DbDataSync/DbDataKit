import { describe, expect, it } from 'vitest'
import { isHeader, isRange, parseClipboard, toClipboard } from './clipboard'
import { pasteInto, setCell } from './editing'
import type { GridColumn } from './cells'

describe('a range copied from a spreadsheet', () => {
  it('is cells split by tabs and rows split by line breaks, the last line break dropped', () => {
    expect(parseClipboard('1\tAda\t2024-01-05\r\n2\tGrace\t2024-02-30\r\n')).toEqual([['1', 'Ada', '2024-01-05'], ['2', 'Grace', '2024-02-30']])
    expect(parseClipboard('a\tb\nc\td')).toEqual([['a', 'b'], ['c', 'd']])
  })

  it('keeps empty cells, and a quoted cell may hold a tab, a line break or a quote', () => {
    expect(parseClipboard('1\t\t3\r\n')).toEqual([['1', '', '3']])
    expect(parseClipboard('"two\nlines"\t"say ""hi"""\r\n')).toEqual([['two\nlines', 'say "hi"']])
    expect(parseClipboard('5" screen\tx\r\n')).toEqual([['5" screen', 'x']])
  })

  it('round trips through the text a spreadsheet takes', () => {
    const rows = [['a\tb', 'q"q'], [null, 'x']]
    expect(parseClipboard(toClipboard(rows))).toEqual([['a\tb', 'q"q'], ['', 'x']])
  })

  it('one cell is no range, so the input takes it as typed text', () => {
    expect(isRange('hello\r\n')).toBe(false)
    expect(isRange('a\tb')).toBe(true)
    expect(isRange('a\r\nb')).toBe(true)
  })
})

describe('a paste into the rows', () => {
  const columns: GridColumn[] = [{ name: 'id', kind: 'int64' }, { name: 'name', kind: 'string', title: 'Full name' }, { name: 'born', kind: 'date' }]

  it('fills from the cell it lands on, adds rows below, and leaves out what falls past the last column', () => {
    const result = pasteInto([['1', 'Ada', null]], columns, { row: 0, column: 1 }, [['Grace', '1906-12-09', 'extra'], ['Linus', '']])
    expect(result.rows).toEqual([['1', 'Grace', '1906-12-09'], [null, 'Linus', null]])
    expect(result).toMatchObject({ pasted: 2, leftOut: 1, header: false })
  })

  it('skips the first row when it names the columns, by name or title', () => {
    expect(isHeader(['ID', 'full name'], columns)).toBe(true)
    const result = pasteInto([], columns, { row: 0, column: 0 }, [['id', 'name', 'born'], ['1', 'Ada', '1815-12-10']])
    expect(result).toMatchObject({ header: true, pasted: 1, rows: [['1', 'Ada', '1815-12-10']] })
  })

  it('a cell typed empty is NULL', () => {
    expect(setCell([['1', 'a']], 0, 1, '')).toEqual([['1', null]])
  })
})
