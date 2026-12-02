import type { ClipboardEvent } from 'react'
import { formatValue, isNumeric, titleOf, type GridColumn } from './cells'
import { parseClipboard } from './clipboard'

/** A row the grid shows: an id unique among the rows, the text of its key for a test or a link, and its values by column name. */
export interface GridRow {
  id: string
  key: string
  values: Record<string, unknown>
}

export interface GridViewProps {
  /** The columns shown, in order. */
  columns: readonly GridColumn[]
  rows: readonly GridRow[]
  offset: number
  limit: number
  /** The id of the selected row, if any. */
  selected?: string | null
  onSelect?: (row: GridRow, index: number) => void
  onPage?: (offset: number) => void
  /** Called with the cells of a range pasted while the grid has the focus; the grid then takes the focus when clicked. */
  onPaste?: (cells: string[][]) => void
  /** The first part of every class name and test id (`dg-grid`, `dg-row`); a host whose styles and tests use its own names passes them. */
  prefix?: string
}

/** A page of rows, read only: a column per column, a row per row, the selected one marked, a pager under it. Props in, markup out. */
export function GridView({ columns, rows, offset, limit, selected, onSelect, onPage, onPaste, prefix = 'dg' }: GridViewProps) {
  const paste = onPaste
    ? (e: ClipboardEvent<HTMLDivElement>) => {
        const text = e.clipboardData.getData('text/plain')
        if (!text) return
        e.preventDefault()
        onPaste(parseClipboard(text))
      }
    : undefined
  return (
    <div className={`${prefix}-grid`} data-testid={`${prefix}-grid`} tabIndex={onPaste ? 0 : undefined} onPaste={paste}>
      <table>
        <thead><tr>{columns.map((c) => <th key={c.name} scope="col">{titleOf(c)}</th>)}</tr></thead>
        <tbody>
          {rows.length === 0 && <tr><td className={`${prefix}-empty`} data-testid={`${prefix}-empty`} colSpan={columns.length || 1}>No rows.</td></tr>}
          {rows.map((row, index) => {
            const isSelected = !!selected && selected === row.id
            return (
              <tr key={row.id} data-testid={`${prefix}-row`} data-key={row.key} aria-selected={isSelected} className={isSelected ? `${prefix}-selected` : undefined} onClick={onSelect ? () => onSelect(row, index) : undefined}>
                {columns.map((c) => <td key={c.name} className={isNumeric(c.kind) ? `${prefix}-num` : undefined}>{formatValue(row.values[c.name])}</td>)}
              </tr>
            )
          })}
        </tbody>
      </table>
      <div className={`${prefix}-pager`}>
        <button type="button" data-testid={`${prefix}-prev`} disabled={offset === 0 || !onPage} onClick={() => onPage?.(Math.max(0, offset - limit))}>Previous</button>
        <span data-testid={`${prefix}-range`}>{rows.length === 0 ? 'No rows' : `${offset + 1}–${offset + rows.length}`}</span>
        <button type="button" data-testid={`${prefix}-next`} disabled={rows.length < limit || !onPage} onClick={() => onPage?.(offset + limit)}>Next</button>
      </div>
    </div>
  )
}
