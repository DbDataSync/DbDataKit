import { isHeader } from './clipboard'
import type { GridColumn } from './cells'

/** A cell's text; null is NULL. */
export type CellText = string | null

/** What a paste did: the rows after it, how many rows it wrote, and the values that fell past the last column and were left out. */
export interface PasteResult {
  rows: CellText[][]
  pasted: number
  /** True when the first row was the spreadsheet's header and was not pasted. */
  header: boolean
  leftOut: number
}

/**
 * Writes a pasted range into the rows from one cell down and to the right, as a spreadsheet does: rows are added below the last one when the range is
 * longer, values past the last column are left out (and counted), and an empty pasted cell is NULL. A first row that names the columns it lands on is
 * the spreadsheet's header and is skipped.
 */
export function pasteInto(rows: readonly (readonly CellText[])[], columns: readonly GridColumn[], at: { row: number; column: number }, cells: readonly (readonly string[])[]): PasteResult {
  const header = cells.length > 1 && isHeader(cells[0]!, columns, at.column)
  const body = header ? cells.slice(1) : cells
  const next = rows.map((r) => [...r])
  let leftOut = 0
  body.forEach((values, i) => {
    const r = at.row + i
    while (next.length <= r) next.push(columns.map(() => null))
    values.forEach((value, j) => {
      const c = at.column + j
      if (c >= columns.length) { leftOut++; return }
      next[r]![c] = value === '' ? null : value
    })
  })
  return { rows: next, pasted: body.length, header, leftOut }
}

/** One cell changed: empty text is NULL. */
export function setCell(rows: readonly (readonly CellText[])[], row: number, column: number, text: string): CellText[][] {
  return rows.map((r, i) => (i === row ? r.map((v, j) => (j === column ? (text === '' ? null : text) : v)) : [...r]))
}

export const emptyRow = (columns: readonly GridColumn[]): CellText[] => columns.map(() => null)
