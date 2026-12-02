import { useMemo } from 'react'
import type { GridColumn } from './cells'
import { EditGrid } from './EditGrid'
import { readTableFile, tableFileColumns, writeTableFile } from './tableFile'

export interface TableFileEditorProps {
  /** The file's text. */
  text: string
  /** Called with the file's new text after each change in the grid. */
  onText?: (text: string) => void
  /** The columns of the table's model, when the project declares the table: they type the file's columns. */
  model?: readonly GridColumn[] | null
  readOnly?: boolean
}

/**
 * A table file in the grid: its fixed rows as cells, each checked against its column's type (from the model, or from the file's typed `columns`),
 * pasted from a spreadsheet or typed. The grid writes the rows back into the text and leaves the rest of the file (`hints`, typed columns) as it is;
 * the columns and the hints are edited in the YAML. A new, empty file of a table the model declares starts from the model's columns. Test ids:
 * `dg-table-file`, `dg-file-problems`, `dg-use-model`, and those of `EditGrid`.
 */
export function TableFileEditor({ text, onText, model, readOnly }: TableFileEditorProps) {
  const read = useMemo(() => readTableFile(text), [text])
  const typed = useMemo(() => (read.file ? tableFileColumns(read.file, model) : null), [read.file, model])
  const write = readOnly || !onText ? undefined : onText
  if (!read.file || !typed) {
    return (
      <div className="dg-table-file" data-testid="dg-table-file" data-state="unreadable">
        <div className="dg-file-problems" role="alert" data-testid="dg-file-problems">
          The grid cannot show this file; edit it as YAML. {read.problems.join(' ')}
        </div>
      </div>
    )
  }
  const file = read.file
  const problems = [...read.problems, ...typed.problems]
  if (file.columns.length === 0) {
    return (
      <div className="dg-table-file" data-testid="dg-table-file" data-state="no-columns">
        <p className="dg-hint">The file names no columns yet.</p>
        {model && model.length > 0 && write
          ? <button type="button" data-testid="dg-use-model" onClick={() => write(writeTableFile(text, [model.map(() => null)], model.map((c) => c.name)))}>Start from the model's {model.length} columns</button>
          : <p className="dg-hint">Write <code>columns: [a, b]</code> in the YAML, or <code>{'{name: a, type: integer}'}</code> for a table with no model.</p>}
      </div>
    )
  }
  return (
    <div className="dg-table-file" data-testid="dg-table-file" data-state="grid">
      {problems.length > 0 && (
        <ul className="dg-file-problems" role="alert" data-testid="dg-file-problems">{problems.map((p, i) => <li key={i}>{p}</li>)}</ul>
      )}
      {file.hints && <p className="dg-hint" data-testid="dg-hints-note">The file has hints for generated rows; they are kept as they are (edit them in the YAML).</p>}
      <EditGrid columns={typed.columns} rows={file.rows ?? []} onRows={write ? (rows) => write(writeTableFile(text, rows)) : undefined} />
    </div>
  )
}
