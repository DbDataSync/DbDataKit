/** What a column holds, as far as a cell's text is concerned. The names are the Store's attribute kinds; `unknown` is a column with no known type, whose text is taken as it is. */
export type ColumnKind =
  | 'boolean' | 'int8' | 'int16' | 'int32' | 'int64' | 'decimal' | 'float' | 'double' | 'string' | 'binary'
  | 'date' | 'time' | 'timestamp' | 'guid' | 'json' | 'xml' | 'interval' | 'list' | 'unmappable' | 'unknown'

/** A column of a grid: its name, its type and what the text of a cell may be. */
export interface GridColumn {
  name: string
  /** A name for people; the name made readable when there is none. */
  title?: string | null
  kind: ColumnKind
  /** The type as written where the column was declared (`DATE`, `DECIMAL(10,2)`, `string`), shown in the header. */
  type?: string | null
  /** False when the column takes no NULL (a key column, a NOT NULL column): an empty cell is then a problem. */
  nullable?: boolean
  /** Part of the table's key: two rows with the same key are a problem. */
  key?: boolean
  /** The values the column allows, when it has a list. */
  allowed?: readonly string[] | null
  /** The longest text, for a text column with a length. */
  length?: number | null
}

/** Which input a column is edited with in a form. The grid edits every cell as text and checks it with `parseCell`. */
export type InputKind = 'checkbox' | 'select' | 'integer' | 'number' | 'date' | 'time' | 'datetime' | 'text' | 'textarea' | 'json'

export function inputKind(column: Pick<GridColumn, 'kind' | 'allowed' | 'length'>): InputKind {
  if (column.allowed?.length) return 'select'
  switch (column.kind) {
    case 'boolean': return 'checkbox'
    case 'int8': case 'int16': case 'int32': case 'int64': return 'integer'
    case 'decimal': case 'float': case 'double': return 'number'
    case 'date': return 'date'
    case 'time': return 'time'
    case 'timestamp': return 'datetime'
    case 'json': return 'json'
    case 'string': return column.length === null || column.length === undefined || column.length > 255 ? 'textarea' : 'text'
    default: return 'text'
  }
}

export type Parsed = { ok: true; value: unknown } | { ok: false; message: string }

const DATE = /^(\d{4})-(\d{2})-(\d{2})$/
const TIME = /^([01]\d|2[0-3]):([0-5]\d)(?::([0-5]\d)(?:\.\d{1,9})?)?$/
const DATETIME = /^(\d{4}-\d{2}-\d{2})[T ]([01]\d|2[0-3]):([0-5]\d)(?::([0-5]\d)(?:\.\d{1,9})?)?(Z|[+-]\d{2}:?\d{2})?$/
const NUMBER = /^[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?$/
const GUID =/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i
const TRUE = new Set(['true', 't', 'yes', 'y', '1'])
const FALSE = new Set(['false', 'f', 'no', 'n', '0'])

/** A calendar date that exists: `2024-02-30` has the shape of a date and is not one. */
function realDate(text: string): boolean {
  const m = DATE.exec(text)
  if (!m) return false
  const [y, mo, d] = [Number(m[1]), Number(m[2]), Number(m[3])]
  const day = new Date(Date.UTC(y, mo - 1, d))
  return day.getUTCFullYear() === y && day.getUTCMonth() === mo - 1 && day.getUTCDate() === d
}

/**
 * What the text of a cell means for a column of its kind: the value, or a sentence saying what the text should be. Empty text is no value (null);
 * whether a column takes no value is `checkCell`'s question. The forms around a store, a table file and a paste all read text this way, so a value one
 * accepts the others accept; the reader of the data (the Store, DuckDB's cast of a table file) is still the authority.
 */
export function parseCell(column: Pick<GridColumn, 'kind' | 'allowed' | 'length'>, text: string): Parsed {
  if (text.trim() === '') return { ok: true, value: null }
  const t = text.trim()
  switch (column.kind) {
    case 'boolean':
      if (TRUE.has(t.toLowerCase())) return { ok: true, value: true }
      return FALSE.has(t.toLowerCase()) ? { ok: true, value: false } : { ok: false, message: 'true or false.' }
    case 'int8': case 'int16': case 'int32': case 'int64':
      return /^[-+]?\d+$/.test(t) ? { ok: true, value: Number(t) } : { ok: false, message: 'A whole number.' }
    case 'decimal': case 'float': case 'double':
      return NUMBER.test(t) ? { ok: true, value: Number(t) } : { ok: false, message: 'A number.' }
    case 'json':
      try { return { ok: true, value: JSON.parse(text) } } catch { return { ok: false, message: 'Not valid JSON.' } }
    case 'date':
      return realDate(t) ? { ok: true, value: t } : { ok: false, message: 'A date as YYYY-MM-DD.' }
    case 'time':
      return TIME.test(t) ? { ok: true, value: t } : { ok: false, message: 'A time as HH:MM or HH:MM:SS.' }
    case 'timestamp': {
      const m = DATETIME.exec(t)
      const ms = m && realDate(m[1]!) ? Date.parse(t.replace(' ', 'T')) : Number.NaN
      return Number.isNaN(ms) ? { ok: false, message: 'A date and time as YYYY-MM-DD HH:MM:SS.' } : { ok: true, value: new Date(ms).toISOString() }
    }
    case 'guid':
      return GUID.test(t) ? { ok: true, value: t } : { ok: false, message: 'A GUID such as 3f2504e0-4f89-11d3-9a0c-0305e82c3301.' }
    default: return { ok: true, value: text }
  }
}

/** The problem with a cell's text in its column, or null: an empty cell where the column takes no NULL, then what `parseCell` says. `null` text is NULL. */
export function checkCell(column: GridColumn, text: string | null): string | null {
  if (text === null || text.trim() === '') {
    if (column.nullable === false || column.key) return column.key ? 'A key column needs a value.' : 'A value is needed: the column takes no NULL.'
    return null
  }
  if (column.allowed?.length && !column.allowed.includes(text.trim())) return `One of ${column.allowed.join(', ')}.`
  const parsed = parseCell(column, text)
  return parsed.ok ? null : parsed.message
}

/** The problems of a grid's rows, by row and column index: each cell's own, then a key that an earlier row already has (named on each of its key cells). */
export function gridProblems(columns: readonly GridColumn[], rows: readonly (readonly (string | null)[])[]): Map<string, string> {
  const problems = new Map<string, string>()
  const keyColumns = columns.map((c, i) => (c.key ? i : -1)).filter((i) => i >= 0)
  const seen = new Map<string, number>()
  rows.forEach((row, r) => {
    columns.forEach((column, c) => {
      const problem = checkCell(column, row[c] ?? null)
      if (problem) problems.set(cellId(r, c), problem)
    })
    if (keyColumns.length === 0 || keyColumns.some((c) => (row[c] ?? '').trim() === '')) return
    const key = JSON.stringify(keyColumns.map((c) => (row[c] ?? '').trim()))
    const first = seen.get(key)
    if (first === undefined) { seen.set(key, r); return }
    for (const c of keyColumns) if (!problems.has(cellId(r, c))) problems.set(cellId(r, c), `Row ${first + 1} has the same key.`)
  })
  return problems
}

export const cellId = (row: number, column: number) => `${row}:${column}`

/** A stored value as a grid cell shows it. */
export function formatValue(value: unknown): string {
  if (value === null || value === undefined) return ''
  if (typeof value === 'boolean') return value ? 'yes' : 'no'
  if (typeof value === 'object') return JSON.stringify(value)
  return String(value)
}

export const isNumeric = (kind: ColumnKind) => kind === 'decimal' || kind.startsWith('int') || kind === 'double' || kind === 'float'

export function titleOf(item: { name: string; title?: string | null }): string {
  return item.title ?? item.name.replace(/_/g, ' ').replace(/^./, (c) => c.toUpperCase())
}

/**
 * The kind of a column from its type as written: a SQL or DuckDB type (`BIGINT`, `DECIMAL(14, 2)`, `TIMESTAMP WITH TIME ZONE`) or one of the table
 * file's descriptor names (`string`, `integer`, `number`, `boolean`, `date`, `datetime`). A type it does not know is `unknown`: its cells are not checked.
 */
export function kindOfType(type: string | null | undefined): ColumnKind {
  if (!type) return 'unknown'
  const t = type.trim().toUpperCase().replace(/\s*\(.*$/, '').replace(/\s+/g, ' ')
  switch (t) {
    case 'STRING': case 'VARCHAR': case 'NVARCHAR': case 'CHAR': case 'NCHAR': case 'TEXT': case 'NTEXT': case 'BPCHAR': case 'CHARACTER VARYING': case 'CHARACTER': return 'string'
    case 'INTEGER': case 'INT': case 'INT4': case 'BIGINT': case 'INT8': case 'LONG': case 'HUGEINT': case 'UBIGINT': case 'UINTEGER': case 'UHUGEINT': return 'int64'
    case 'SMALLINT': case 'INT2': case 'SHORT': case 'USMALLINT': return 'int16'
    case 'TINYINT': case 'INT1': case 'UTINYINT': return 'int8'
    case 'DECIMAL': case 'NUMERIC': case 'MONEY': return 'decimal'
    case 'NUMBER': case 'DOUBLE': case 'DOUBLE PRECISION': case 'FLOAT8': return 'double'
    case 'REAL': case 'FLOAT': case 'FLOAT4': return 'float'
    case 'BOOLEAN': case 'BOOL': case 'BIT': case 'LOGICAL': return 'boolean'
    case 'DATE': return 'date'
    case 'TIME': return 'time'
    case 'DATETIME': case 'DATETIME2': case 'TIMESTAMP': case 'TIMESTAMPTZ': case 'TIMESTAMP WITH TIME ZONE': case 'TIMESTAMP WITHOUT TIME ZONE': case 'DATETIMEOFFSET': case 'SMALLDATETIME': return 'timestamp'
    case 'UUID': case 'UNIQUEIDENTIFIER': case 'GUID': return 'guid'
    case 'JSON': case 'JSONB': return 'json'
    case 'BLOB': case 'BYTEA': case 'VARBINARY': case 'BINARY': return 'binary'
    default: return 'unknown'
  }
}
