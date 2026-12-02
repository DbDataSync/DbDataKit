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
