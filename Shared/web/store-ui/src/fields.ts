import { formatValue, inputKind as gridInputKind, parseCell, type GridColumn, type InputKind as GridInputKind, type Parsed as GridParsed } from '@dbdatakit/data-grid'
import type { AttributeSchema, EntitySchema, RowChange, RowValues } from './types'

/**
 * The adapter between the Store's attributes and the shared grid's columns: the cell parsing lives in `@dbdatakit/data-grid`, and these keep the
 * names and the behaviour the Store's controls have always had (a checkbox is `'true'` or not; a select's value is the text chosen).
 */
export type InputKind = GridInputKind

/** The grid's column for an attribute: its kind and type, its list of values, its length. NULL is the Store's to refuse, so the column takes it. */
export function columnOf(attribute: AttributeSchema): GridColumn {
  return { name: attribute.name, title: attribute.title, kind: attribute.kind, type: attribute.type, allowed: attribute.allowed, length: attribute.length }
}

/** Which input an attribute is edited with. The server's rules decide what is accepted; this only chooses a control and parses what was typed. */
export function inputKind(attribute: AttributeSchema): InputKind {
  return gridInputKind(columnOf(attribute))
}

export type Parsed = GridParsed

/** What a typed value means for the wire. Empty means "no value" (null); the server's `required` and defaults say whether that is allowed. */
export function parseInput(attribute: AttributeSchema, text: string): Parsed {
  const kind = inputKind(attribute)
  if (kind === 'checkbox') return { ok: true, value: text === 'true' }
  if (text.trim() === '') return { ok: true, value: null }
  if (kind === 'select') return { ok: true, value: text }
  return parseCell(columnOf(attribute), text)
}

/** A stored value as the text of its input. */
export function toInput(attribute: AttributeSchema, value: unknown): string {
  if (value === null || value === undefined) return ''
  if (inputKind(attribute) === 'json') return typeof value === 'string' ? value : JSON.stringify(value, null, 2)
  if (inputKind(attribute) === 'datetime' && typeof value === 'string') return value.replace(/Z$/, '').slice(0, 19)
  return String(value)
}

/** A stored value as a grid cell shows it. */
export function formatCell(_attribute: AttributeSchema, value: unknown): string {
  return formatValue(value)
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
    const parsed = parseInput(attribute, typed)
    if (!parsed.ok) { problems[attribute.name] = parsed.message; continue }
    if (original === null) {
      if (parsed.value !== null && !(attribute.kind === 'boolean' && typed === '' )) values[attribute.name] = parsed.value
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
      const parsed = attribute.allowed?.length ? { ok: true as const, value: text.trim() } : parseCell(columnOf(attribute), text)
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
