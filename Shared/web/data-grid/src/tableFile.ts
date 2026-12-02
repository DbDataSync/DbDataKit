import { Document, LineCounter, Scalar, YAMLSeq, isMap, isScalar, isSeq, parseDocument, type Node } from 'yaml'
import { kindOfType, type GridColumn } from './cells'
import type { CellText } from './editing'

/**
 * The table file (`table-file/1`): a table's rows as YAML, `columns` named once and each row a list of values in that order, with the generator's
 * `hints` beside them. This is the editor's side of the format; `DbDataKit.SampleData`'s `TableFile` is its reader and the authority.
 * Design: Shared/src/DbDataKit.SampleData/README.md, "Table files".
 *
 * Values are read as text, as that reader reads them: a plain `null` (any case), `~` or empty value is NULL, and a quoted one is its text, so `"null"`
 * is the word. The file is parsed with YAML's failsafe schema for the same reason: `01234` stays the text `01234`, never the number 1234.
 */

/** A column as the file names it: a bare name (typed by the table's model), or `{name, type, nullable, key}` for a table with no model. */
export interface TableFileColumn {
  name: string
  type: string | null
  nullable: boolean
  key: boolean
}

export interface TableFileData {
  columns: TableFileColumn[]
  /** The fixed rows, one text per column; null when the file has no `rows:`. */
  rows: CellText[][] | null
  /** The file has `hints:` (edited as YAML; the grid leaves them as they are). */
  hints: boolean
}

export interface TableFileRead {
  /** The file, or null when it is not a table file the grid can show (the problems say why). */
  file: TableFileData | null
  /** What is wrong with the file, each with its line when it has one. Some leave the file readable (a row of the wrong length is shown filled out). */
  problems: string[]
}

const NULL_WORDS = new Set(['', '~', 'null', 'Null', 'NULL'])

function cellText(node: unknown): CellText {
  if (node === null || node === undefined) return null
  if (!isScalar(node)) return JSON.stringify((node as { toJSON(): unknown }).toJSON())
  const value = node.value === null || node.value === undefined ? '' : String(node.value)
  return node.type === Scalar.PLAIN && NULL_WORDS.has(value) ? null : value
}

/** Reads a table file's text. An empty text is a new file: no columns and no rows yet. */
export function readTableFile(text: string): TableFileRead {
  if (text.trim() === '') return { file: { columns: [], rows: null, hints: false }, problems: [] }
  const lines = new LineCounter()
  const doc = parseDocument(text, { schema: 'failsafe', lineCounter: lines, prettyErrors: false })
  if (doc.errors.length > 0) return { file: null, problems: doc.errors.map((e) => `line ${lines.linePos(e.pos[0]).line}: ${e.message.split('\n')[0]}`) }
  const lineOf = (node: unknown) => (node && typeof node === 'object' && 'range' in node && Array.isArray((node as Node).range) ? lines.linePos((node as Node).range![0]).line : 1)
  const root = doc.contents
  if (!isMap(root)) return { file: null, problems: ['A table file is a mapping with `columns` and `rows` or `hints`.'] }
  const problems: string[] = []
  const columnsNode = root.get('columns', true)
  const columns: TableFileColumn[] = []
  if (columnsNode !== undefined && !isSeq(columnsNode)) return { file: null, problems: [`line ${lineOf(columnsNode)}: \`columns\` is a list of column names, or of \`{name, type}\` for a table with no model.`] }
  for (const item of isSeq(columnsNode) ? columnsNode.items : []) {
    if (isScalar(item) && String(item.value ?? '') !== '') columns.push({ name: String(item.value), type: null, nullable: true, key: false })
    else if (isMap(item) && item.get('name')) {
      const flag = (k: string, fallback: boolean) => { const v = item.get(k); return v === 'true' ? true : v === 'false' ? false : fallback }
      columns.push({ name: String(item.get('name')), type: item.get('type') ? String(item.get('type')) : null, nullable: flag('nullable', true), key: flag('key', false) })
    } else problems.push(`line ${lineOf(item)}: a column is a name, or \`{name, type}\`.`)
  }
  const rowsNode = root.get('rows', true)
  let rows: CellText[][] | null = null
  if (rowsNode !== undefined && rowsNode !== null && !(isScalar(rowsNode) && cellText(rowsNode) === null)) {
    if (!isSeq(rowsNode)) return { file: null, problems: [`line ${lineOf(rowsNode)}: \`rows\` is a list of rows, each a list of values in the order of \`columns\`.`] }
    rows = []
    for (const row of rowsNode.items) {
      if (!isSeq(row)) return { file: null, problems: [`line ${lineOf(row)}: a row is a list of values in the order of \`columns\`, such as \`- [1, shipped]\`.`] }
      const values = row.items.map(cellText)
      if (columns.length > 0 && values.length !== columns.length) {
        problems.push(`line ${lineOf(row)}: the row has ${values.length} value(s) and \`columns\` names ${columns.length}; a row gives every column, \`null\` where it has no value.`)
        while (values.length < columns.length) values.push(null)
      }
      rows.push(values)
    }
  } else if (rowsNode !== undefined) rows = []
  return { file: { columns, rows, hints: root.has('hints') }, problems }
}

function scalar(text: CellText): Scalar {
  if (text === null) return new Scalar('null')
  const s = new Scalar(text)
  // a text the reader would take for NULL is quoted, so it stays the text; YAML quotes any other text that cannot be written plain
  if (NULL_WORDS.has(text)) s.type = Scalar.QUOTE_DOUBLE
  return s
}

function flowList(texts: readonly CellText[]): YAMLSeq {
  const seq = new YAMLSeq()
  seq.flow = true
  seq.items = texts.map(scalar)
  return seq
}

/**
 * The file's text with its rows replaced (and its column names, when `columns` is given), everything else (`hints`, typed columns, comments outside
 * the rows) kept as it was. Each row is written on one line, `- [1, 10, shipped]`, NULL as `null`.
 */
export function writeTableFile(text: string, rows: readonly (readonly CellText[])[], columns?: readonly string[]): string {
  const parsed = text.trim() === '' ? null : parseDocument(text, { schema: 'failsafe' })
  const doc = parsed && parsed.errors.length === 0 && isMap(parsed.contents) ? parsed : new Document({}, { schema: 'failsafe' })
  if (columns) doc.set('columns', flowList(columns))
  const seq = new YAMLSeq()
  seq.items = rows.map(flowList)
  doc.set('rows', seq)
  return doc.toString({ flowCollectionPadding: false, lineWidth: 0 })
}

/**
 * The grid's columns for a table file: each column the file names, typed by the model's column of that name when the model has the table, by the file's
 * own `type` otherwise; a column with neither is shown with no type and its cells are not checked. The model's key and NOT NULL carry over.
 */
export function tableFileColumns(file: TableFileData, model?: readonly GridColumn[] | null): { columns: GridColumn[]; problems: string[] } {
  const problems: string[] = []
  const columns = file.columns.map((c): GridColumn => {
    const declared = model?.find((m) => m.name.toLowerCase() === c.name.toLowerCase())
    if (declared) return { ...declared, name: c.name }
    if (model && model.length > 0) problems.push(`\`${c.name}\` is not a column of the table's model.`)
    return { name: c.name, kind: kindOfType(c.type), type: c.type, nullable: c.nullable && !c.key, key: c.key }
  })
  return { columns, problems }
}
