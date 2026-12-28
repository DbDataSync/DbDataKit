import { parseYaml, setAt } from '@dbdatakit/shell'
import type { BuildColumnType } from '../api'

/**
 * A `kind: native` model holds a query in its engine's own dialect on one connection, either in `kind.native.query` or in a `.native.sql` file beside the definition. These read what **Describe columns** needs from
 * the model and write its answer into the model's `columns:`.
 */
export interface NativeModel {
  /** The query, or null when the model's text holds none (it may be in the file beside it, <see cref="nativeSqlPath"/>). */
  query: string | null
  /** The connections the model names (`connections:`); empty when the project's or a folder's default applies. */
  connections: string[]
}

export const nativeSqlPath = (path: string) => path.replace(/\.ya?ml$/, '.native.sql')

/** The native model of a `models/*.yml` text, or null when the text is not one. */
export function nativeModelOf(path: string, text: string): NativeModel | null {
  if (!/^models\/(?!.*(^|\/)_).*\.ya?ml$/.test(path)) return null
  const root = parseYaml(text).value as { kind?: unknown; connections?: unknown; 'connections='?: unknown } | undefined
  const kind = root?.kind
  const native = kind === 'native' ? {} : typeof kind === 'object' && kind !== null && 'native' in kind ? ((kind as { native: unknown }).native ?? {}) : null
  if (native === null) return null
  const query = (native as { query?: unknown }).query
  const named = root?.connections ?? root?.['connections=']
  return { query: typeof query === 'string' ? query : null, connections: Array.isArray(named) ? named.filter((c): c is string => typeof c === 'string') : [] }
}

/**
 * The model's text with `columns:` set to the columns the query returns, in the query's order. A column the model already declares keeps its other keys (description, checks). A column whose type has no logical type
 * is left out; the caller names it.
 */
export function writeModelColumns(text: string, columns: readonly BuildColumnType[]): string {
  const root = parseYaml(text).value as { columns?: unknown } | undefined
  const declared = new Map((Array.isArray(root?.columns) ? root.columns : []).map((c) => [String((c as { name?: unknown }).name), c as Record<string, unknown>]))
  const written = columns.filter((c) => c.type !== null).map((c) => {
    const { nullable: _, ...kept } = declared.get(c.name) ?? {}
    return { ...kept, name: c.name, type: c.type, ...(c.nullable ? {} : { nullable: false }) }
  })
  return setAt(text, ['columns'], written)
}
