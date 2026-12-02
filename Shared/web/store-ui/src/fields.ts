import { inputKind, parseCell, type GridColumn, type Parsed } from '@dbdatakit/data-grid'
import type { AttributeSchema, EntitySchema, RowChange, RowValues, StoredRow } from './types'

/**
 * The shared grid's column for an attribute: its kind and type, its list of values, its length. The controls choose an input with data-grid's
 * `inputKind` of it and read typed text with its `parseCell`. NULL is the Store's to refuse, so the column takes it.
 */
export function columnOf(attribute: AttributeSchema): GridColumn {
  return { name: attribute.name, title: attribute.title, kind: attribute.kind, type: attribute.type, allowed: attribute.allowed, length: attribute.length }
}

/** The id of a row among an entity's rows in the grid: its key's values. */
export function rowIdOf(entity: EntitySchema, values: RowValues): string {
  return entity.key.map((k) => String(values[k])).join('\u0001')
}

/** An entity's rows as the shared grid's rows: the key as the row's id and, joined by `/`, as its `data-key`. */
export function gridRowsOf(entity: EntitySchema, rows: readonly StoredRow[]) {
  return rows.map((row) => ({ id: rowIdOf(entity, row.values), key: entity.key.map((k) => String(row.values[k])).join('/'), values: row.values }))
}

/** The attributes shown, in the order `columns` names them (unknown names left out); all of them without `columns`. */
export function shownAttributes(entity: EntitySchema, columns?: readonly string[]): AttributeSchema[] {
  return columns ? columns.map((c) => entity.attributes.find((a) => a.name === c)).filter((a): a is AttributeSchema => !!a) : entity.attributes
}

/** A stored value as the text of its input. */
export function toInput(attribute: AttributeSchema, value: unknown): string {
  if (value === null || value === undefined) return ''
  const kind = inputKind(columnOf(attribute))
  if (kind === 'json') return typeof value === 'string' ? value : JSON.stringify(value, null, 2)
  if (kind === 'datetime' && typeof value === 'string') return value.replace(/Z$/, '').slice(0, 19)
  return String(value)
}

/**
 * What typed or pasted text means for an attribute: the text chosen from its list of values (trimmed, empty is null), otherwise data-grid's
 * `parseCell` of its column. A checkbox's text is `'true'` or `'false'`, which `parseCell` reads; an empty one is no value.
 */
function readText(attribute: AttributeSchema, text: string): Parsed {
  if (attribute.allowed?.length) return { ok: true, value: text.trim() === '' ? null : text.trim() }
  return parseCell(columnOf(attribute), text)
}

export function keyOf(entity: EntitySchema, values: RowValues): RowValues {
  return Object.fromEntries(entity.key.map((name) => [name, values[name]]))
}

export function titleOf(item: { name: string; title: string | null }): string {
  return item.title ?? item.name.replace(/_/g, ' ').replace(/^./, (c) => c.toUpperCase())
}

/** The attributes a person edits: all of them, the key's only when the row is new (a key never changes). */
export function editable(entity: EntitySchema, isNew: boolean): AttributeSchema[] {
  return entity.attributes.filter((a) => isNew || !entity.key.includes(a.name))
}

export interface DraftResult {
  /** The change to send, or null when nothing changed (an update) or a value did not parse. */
  change: RowChange | null
  /** Parse problems by attribute. */
  problems: Record<string, string>
}

/**
 * The change a form's text makes. An insert carries every value that is not empty (so the model's defaults apply to the rest); an update carries only the attributes that differ from the row
 * it read, on the version it read. Rules are the server's: nothing is checked here beyond what the text can mean.
 */
export function draftChange(entity: EntitySchema, original: { values: RowValues; version: number } | null, text: Record<string, string>): DraftResult {
  const problems: Record<string, string> = {}
  const values: RowValues = {}
  for (const attribute of editable(entity, original === null)) {
    const typed = text[attribute.name] ?? ''
    const parsed = readText(attribute, typed)
    if (!parsed.ok) { problems[attribute.name] = parsed.message; continue }
    if (original === null) {
      if (parsed.value !== null) values[attribute.name] = parsed.value
    } else if (!sameValue(original.values[attribute.name], parsed.value)) values[attribute.name] = parsed.value
  }
  if (Object.keys(problems).length > 0) return { change: null, problems }
  if (original === null) return { change: { action: 'insert', entity: entity.name, values }, problems }
  if (Object.keys(values).length === 0) return { change: null, problems }
  return { change: { action: 'update', entity: entity.name, key: keyOf(entity, original.values), expected_version: original.version, values }, problems }
}

/**
 * The inserts that rows pasted into an entity's grid make, one per row that is not empty: each cell read as its attribute's grid column reads it (so a
 * spreadsheet's `TRUE` or `1` is true), an empty cell left out so the model's defaults apply. Null when a cell does not parse; the grid shows why.
 */
export function pastedInserts(entity: EntitySchema, attributes: readonly AttributeSchema[], rows: readonly (readonly (string | null)[])[]): RowChange[] | null {
  const changes: RowChange[] = []
  for (const row of rows) {
    if (row.every((cell) => cell === null || cell.trim() === '')) continue
    const values: RowValues = {}
    for (const [i, attribute] of attributes.entries()) {
      const text = row[i] ?? null
      if (text === null || text.trim() === '') continue
      const parsed = readText(attribute, text)
      if (!parsed.ok) return null
      values[attribute.name] = parsed.value
    }
    changes.push({ action: 'insert', entity: entity.name, values })
  }
  return changes
}

function sameValue(a: unknown, b: unknown): boolean {
  if (a === null || a === undefined) return b === null || b === undefined
  if (b === null || b === undefined) return false
  if (typeof a === 'object' || typeof b === 'object') return JSON.stringify(a) === JSON.stringify(b)
  return String(a) === String(b)
}
