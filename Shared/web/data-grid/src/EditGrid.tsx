import { useMemo, useRef, useState, type ClipboardEvent, type KeyboardEvent } from 'react'
import { cellId, gridProblems, isNumeric, titleOf, type GridColumn } from './cells'
import { isRange, parseClipboard } from './clipboard'
import { emptyRow, pasteInto, setCell, type CellText, type PasteResult } from './editing'

export interface EditGridProps {
  columns: readonly GridColumn[]
  rows: readonly (readonly CellText[])[]
  /** Called with the rows after each change; without it the grid is read only. */
  onRows?: (rows: CellText[][]) => void
  /** Offers to add and remove rows (on by default). */
  rowButtons?: boolean
  /** Problems the host found beyond the cells' own checks, by `cellId`, marked and listed like them; a cell's own problem comes first. */
  problems?: ReadonlyMap<string, string>
}

/**
 * Rows edited cell by cell, like a spreadsheet: each cell is text, checked against its column's type as it is typed (`checkCell`), a key repeated in a
 * later row is flagged, and a range copied from a spreadsheet and pasted into a cell fills the cells from there down and to the right, adding rows
 * below. An empty cell is NULL. Enter and the arrow keys up and down move between rows. Test ids: `dg-edit`, `dg-cell` (with `data-row`, `data-column`,
 * `data-problem`), `dg-problems`, `dg-problem`, `dg-add-row`, `dg-remove-row`, `dg-paste-note`.
 */
export function EditGrid({ columns, rows, onRows, rowButtons = true, problems: found }: EditGridProps) {
  const readOnly = !onRows
  const own = useMemo(() => gridProblems(columns, rows), [columns, rows])
  const problems = found ? new Map([...found, ...own]) : own
  const [note, setNote] = useState<string | null>(null)
  const table = useRef<HTMLTableElement>(null)
  const focus = (row: number, column: number) => {
    const input = table.current?.querySelector<HTMLInputElement>(`input[data-row="${row}"][data-column="${column}"]`)
    input?.focus()
    input?.select()
  }
  const paste = (row: number, column: number) => (e: ClipboardEvent<HTMLInputElement>) => {
    if (readOnly) return
    const text = e.clipboardData.getData('text/plain')
    if (!isRange(text)) return
    e.preventDefault()
    apply(pasteInto(rows, columns, { row, column }, parseClipboard(text)))
  }
  const apply = (result: PasteResult) => {
    onRows?.(result.rows)
    const parts = [`Pasted ${result.pasted} row${result.pasted === 1 ? '' : 's'}`]
    if (result.header) parts.push('the first row named the columns and was left out')
    if (result.leftOut > 0) parts.push(`${result.leftOut} value${result.leftOut === 1 ? '' : 's'} past the last column ${result.leftOut === 1 ? 'was' : 'were'} left out`)
    setNote(parts.join('; ') + '.')
  }
  // a range pasted while the grid has the focus but no cell does (an empty grid, the bar under it) goes under the last row
  const pasteBelow = (e: ClipboardEvent<HTMLDivElement>) => {
    if (readOnly || e.defaultPrevented || (e.target as HTMLElement).tagName === 'INPUT') return
    const text = e.clipboardData.getData('text/plain')
    if (!text) return
    e.preventDefault()
    apply(pasteInto(rows, columns, { row: rows.length, column: 0 }, parseClipboard(text)))
  }
  const keys = (row: number, column: number) => (e: KeyboardEvent<HTMLInputElement>) => {
    if (e.key === 'ArrowDown' || e.key === 'Enter') {
      e.preventDefault()
      if (row + 1 < rows.length) focus(row + 1, column)
      else if (e.key === 'Enter' && !readOnly && rowButtons) { onRows([...rows.map((r) => [...r]), emptyRow(columns)]); setTimeout(() => focus(row + 1, column)) }
    } else if (e.key === 'ArrowUp' && row > 0) { e.preventDefault(); focus(row - 1, column) }
  }
  const listed = [...problems.entries()].map(([id, message]) => {
    const [r, c] = id.split(':').map(Number) as [number, number]
    return { r, c, message }
  }).sort((a, b) => a.r - b.r || a.c - b.c)
  return (
    <div className="dg-edit" data-testid="dg-edit" data-problems={problems.size} tabIndex={readOnly ? undefined : -1} onPaste={pasteBelow}>
      <div className="dg-scroll">
        <table ref={table}>
          <thead>
            <tr>
              <th scope="col" className="dg-rownum">#</th>
              {columns.map((c) => (
                <th key={c.name} scope="col" title={c.type ?? undefined}>
                  {titleOf(c)}{c.key ? <span className="dg-key" title="key"> (key)</span> : null}
                  {c.type ? <span className="dg-type">{c.type}</span> : null}
                </th>
              ))}
              {rowButtons && !readOnly && <th scope="col" aria-label="Row actions" />}
            </tr>
          </thead>
          <tbody>
            {rows.map((row, r) => (
              <tr key={r} data-testid="dg-edit-row">
                <th scope="row" className="dg-rownum">{r + 1}</th>
                {columns.map((column, c) => {
                  const problem = problems.get(cellId(r, c))
                  const text = row[c] ?? null
                  return (
                    <td key={column.name} className={`${problem ? 'dg-invalid' : ''}${isNumeric(column.kind) ? ' dg-num' : ''}`.trim() || undefined}>
                      <input data-testid="dg-cell" data-row={r} data-column={c} data-name={column.name} data-problem={problem ?? undefined}
                        aria-label={`Row ${r + 1}, ${titleOf(column)}`} aria-invalid={problem ? true : undefined} title={problem}
                        value={text ?? ''} placeholder={text === null ? 'null' : undefined} readOnly={readOnly}
                        onChange={(e) => onRows?.(setCell(rows, r, c, e.target.value))} onPaste={paste(r, c)} onKeyDown={keys(r, c)} />
                    </td>
                  )
                })}
                {rowButtons && !readOnly && (
                  <td><button type="button" className="dg-remove" data-testid="dg-remove-row" aria-label={`Remove row ${r + 1}`} onClick={() => onRows(rows.filter((_, i) => i !== r).map((x) => [...x]))}>×</button></td>
                )}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <div className="dg-bar">
        {rowButtons && !readOnly && <button type="button" data-testid="dg-add-row" onClick={() => onRows([...rows.map((r) => [...r]), emptyRow(columns)])}>Add row</button>}
        <span className="dg-hint">{readOnly ? 'Read only.' : 'Type in a cell, or copy cells in a spreadsheet and paste them into a cell. An empty cell is NULL.'}</span>
      </div>
      {note && <div className="dg-note" role="status" data-testid="dg-paste-note">{note}</div>}
      {listed.length > 0 && (
        <ul className="dg-problems" role="alert" data-testid="dg-problems">
          {listed.map((p) => (
            <li key={`${p.r}:${p.c}`} data-testid="dg-problem" data-row={p.r} data-column={p.c}>
              <button type="button" className="dg-link" onClick={() => focus(p.r, p.c)}>Row {p.r + 1}, {titleOf(columns[p.c]!)}</button>: {p.message}
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}
