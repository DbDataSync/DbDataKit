import { kindOfType, type GridColumn } from '@dbdatakit/data-grid'
import { parseYaml } from '@dbdatakit/shell'

/**
 * Where a build project declares a table: the model file `models/<schema>/<table>.yml`, or `models/<schema>.<table>.yml` in a project that names its
 * model files with dots. The first of them the draft has is the one; none means the project does not declare the table.
 */
export function buildModelPathOf(table: string, paths: readonly string[]): string | null {
  const dot = table.indexOf('.')
  if (dot < 0) return null
  const candidates = [`models/${table.slice(0, dot)}/${table.slice(dot + 1)}.yml`, `models/${table}.yml`]
  return candidates.find((p) => paths.includes(p)) ?? null
}

/**
 * The columns a build model declares (`columns:` with `name`, `type` and `nullable`, and `grain` as the key), as the grid's columns; null when the
 * file declares none, so the table file's own `columns` type it instead. The model file's reader in dbdatabuild is the authority; this only reads
 * what the grid needs to check a cell.
 */
export function buildModelColumns(text: string): GridColumn[] | null {
  const doc = parseYaml(text).value as { columns?: unknown; grain?: unknown } | null | undefined
  if (!doc || typeof doc !== 'object' || !Array.isArray(doc.columns)) return null
  const grain = Array.isArray(doc.grain) ? doc.grain.map(String) : typeof doc.grain === 'string' ? [doc.grain] : []
  const columns: GridColumn[] = []
  for (const item of doc.columns as unknown[]) {
    if (!item || typeof item !== 'object' || typeof (item as { name?: unknown }).name !== 'string') continue
    const c = item as { name: string; type?: unknown; nullable?: unknown }
    const type = typeof c.type === 'string' ? c.type : null
    const key = grain.some((g) => g.toLowerCase() === c.name.toLowerCase())
    columns.push({ name: c.name, kind: kindOfType(type), type, nullable: c.nullable === false || key ? false : true, key })
  }
  return columns.length > 0 ? columns : null
}

/**
 * Where a store project declares a table `<model>.<entity>`: the model file `models/<model>.yaml` (or `.yml`) of the draft, the file a new model of
 * the project gets. A model whose file has another name is not found, and the table file's own `columns` type it instead.
 */
export function storeModelPathOf(table: string, paths: readonly string[]): string | null {
  const dot = table.indexOf('.')
  if (dot < 0) return null
  const model = table.slice(0, dot)
  return [`models/${model}.yaml`, `models/${model}.yml`].find((p) => paths.includes(p)) ?? null
}

/**
 * The columns an entity of a store model declares (its `attributes` with `type` and `required`, and its `key`), as the grid's columns; null when the
 * model has no such entity. The Store's model reader is the authority; this only reads what the grid needs to check a cell.
 */
export function storeEntityColumns(text: string, entity: string): GridColumn[] | null {
  const doc = parseYaml(text).value as { entities?: Record<string, unknown> } | null | undefined
  const found = doc && typeof doc === 'object' && doc.entities && typeof doc.entities === 'object' ? (doc.entities as Record<string, unknown>)[entity] : undefined
  if (!found || typeof found !== 'object') return null
  const e = found as { key?: unknown; attributes?: unknown }
  const key = Array.isArray(e.key) ? e.key.map(String) : typeof e.key === 'string' ? [e.key] : []
  if (!e.attributes || typeof e.attributes !== 'object') return null
  const columns: GridColumn[] = []
  for (const [name, value] of Object.entries(e.attributes as Record<string, unknown>)) {
    const a = (value && typeof value === 'object' ? value : {}) as { type?: unknown; required?: unknown; allowed?: unknown; title?: unknown }
    const type = typeof a.type === 'string' ? a.type : typeof value === 'string' ? value : null
    const isKey = key.includes(name)
    columns.push({
      name, title: typeof a.title === 'string' ? a.title : null, kind: kindOfType(type), type, key: isKey, nullable: !(isKey || a.required === true),
      allowed: Array.isArray(a.allowed) ? a.allowed.map(String) : null,
    })
  }
  return columns.length > 0 ? columns : null
}
