import { cellId, inputKind, parseCell, type GridColumn, type Parsed } from '@dbdatakit/data-grid'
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

/** One pasted row read as its attributes' values: the cells that are not empty in `values`, and every shown attribute's value (empty is null) in `all`. */
export interface PastedRow {
  values: RowValues
  all: RowValues
}

/**
 * The rows pasted into an entity's grid, read as their attributes' grid columns read them, rows that are all empty left out. Null when a cell does not
 * parse; the grid shows why.
 */
export function pastedRows(attributes: readonly AttributeSchema[], rows: readonly (readonly (string | null)[])[]): PastedRow[] | null {
  const read: PastedRow[] = []
  for (const row of rows) {
    if (row.every((cell) => cell === null || cell.trim() === '')) continue
    const values: RowValues = {}
    const all: RowValues = {}
    for (const [i, attribute] of attributes.entries()) {
      const text = row[i] ?? null
      if (text === null || text.trim() === '') { all[attribute.name] = null; continue }
      const parsed = readText(attribute, text)
      if (!parsed.ok) return null
      values[attribute.name] = parsed.value
      all[attribute.name] = parsed.value
    }
    read.push({ values, all })
  }
  return read
}

/** The key of a pasted row, or null when the grid does not show every key attribute or one of them is empty (the row can only be new). */
export function pastedKeyOf(entity: EntitySchema, row: PastedRow): RowValues | null {
  if (!entity.key.every((k) => row.values[k] !== undefined && row.values[k] !== null)) return null
  return keyOf(entity, row.values)
}

/** The pasted rows the Store cannot take because a key attribute it does not fill (one with no default) has no value. */
export interface KeylessRows {
  /** The indexes of those rows in the grid; they are not sent. */
  rows: Set<number>
  /** The mark for each of their empty key cells, by `cellId`. */
  problems: Map<string, string>
  /** The key attributes with no default that the grid does not show: every pasted row lacks them. */
  hidden: AttributeSchema[]
}

export const KEY_NEEDED = 'The key is needed to add or update a row.'

export function keylessRows(entity: EntitySchema, attributes: readonly AttributeSchema[], rows: readonly (readonly (string | null)[])[]): KeylessRows {
  const needed = entity.attributes.filter((a) => entity.key.includes(a.name) && a.default === null)
  const hidden = needed.filter((a) => !attributes.some((shown) => shown.name === a.name))
  const keyless: KeylessRows = { rows: new Set(), problems: new Map(), hidden }
  rows.forEach((row, r) => {
    if (row.every((cell) => cell === null || cell.trim() === '')) return
    if (hidden.length > 0) keyless.rows.add(r)
    for (const key of needed) {
      const c = attributes.findIndex((a) => a.name === key.name)
      if (c < 0 || (row[c] ?? '').trim() !== '') continue
      keyless.rows.add(r)
      keyless.problems.set(cellId(r, c), KEY_NEEDED)
    }
  })
  return keyless
}

/** What a paste writes: the changes in the pasted order; how many rows are new, update a row or are the same as the row stored; and how many stored values the updates clear. */
export interface PastePlan {
  changes: RowChange[]
  inserts: number
  updates: number
  unchanged: number
  cleared: number
}

/**
 * The write rows pasted into an entity's grid make, given the rows already stored under their keys (by `rowIdOf`). A row whose key is new is an insert of
 * its cells that are not empty (the model's defaults apply to the rest). A row whose key exists updates that row on the version it read, with every shown
 * attribute that differs from it: an empty cell clears the value, as it does in the row's form. A row equal to the stored one writes nothing.
 */
export function pastePlan(entity: EntitySchema, rows: readonly PastedRow[], stored: ReadonlyMap<string, StoredRow>): PastePlan {
  const plan: PastePlan = { changes: [], inserts: 0, updates: 0, unchanged: 0, cleared: 0 }
  for (const row of rows) {
    const key = pastedKeyOf(entity, row)
    const current = key ? stored.get(rowIdOf(entity, key)) : undefined
    if (!key || !current) {
      plan.changes.push({ action: 'insert', entity: entity.name, values: row.values })
      plan.inserts++
      continue
    }
    const values: RowValues = {}
    for (const [name, value] of Object.entries(row.all)) {
      if (entity.key.includes(name)) continue
      if (!sameValue(current.values[name], value)) values[name] = value
    }
    if (Object.keys(values).length === 0) { plan.unchanged++; continue }
    plan.changes.push({ action: 'update', entity: entity.name, key, expected_version: current.version, values })
    plan.updates++
    plan.cleared += Object.values(values).filter((value) => value === null).length
  }
  return plan
}

/** The keys of pasted rows to look up before the plan is made, each once. */
export function pastedKeys(entity: EntitySchema, rows: readonly PastedRow[]): RowValues[] {
  const seen = new Map<string, RowValues>()
  for (const row of rows) {
    const key = pastedKeyOf(entity, row)
    if (key) seen.set(rowIdOf(entity, key), key)
  }
  return [...seen.values()]
}

function sameValue(a: unknown, b: unknown): boolean {
  if (a === null || a === undefined) return b === null || b === undefined
  if (b === null || b === undefined) return false
  if (typeof a === 'object' || typeof b === 'object') return JSON.stringify(a) === JSON.stringify(b)
  return String(a) === String(b)
}
