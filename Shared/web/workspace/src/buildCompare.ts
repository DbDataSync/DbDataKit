import limits from '../../../src/DbDataKit.Build.Commands/Runner/view-limits.json'

/**
 * What the Runner's `compare` task answers: the document of `connection compare`. The counts, columns and types are also recorded on the run; the values (`samples`, the smallest and largest of a column) are
 * only in this answer (Design: docs/authoring-metadata.md#rows-and-trials-are-answered-never-kept).
 */
export interface CompareData {
  connection: string; against_connection: string | null
  left: { table: string; rows: number; columns: number }
  right: { table: string; rows: number; columns: number }
  key: { columns: string[]; source: string }
  schema: {
    compared_columns: string[]; only_left: string[]; only_right: string[]
    not_compared: { column: string; reason: string }[]
    type_differences: { column: string; left_type: string; right_type: string }[]
  }
  duplicate_keys: { left: number; right: number }
  rows: {
    compared: boolean; only_left: number; only_right: number; matched: number; differing: number
    differing_by_column: Record<string, number>
    partial: { buckets_differing: number; buckets: number; rows_in_differing_buckets: number; columns_differing: string[] } | null
  }
  column_stats: { column: string; left_non_null: number; right_non_null: number; left_min?: string | null; left_max?: string | null; right_min?: string | null; right_max?: string | null }[]
  samples: {
    only_left: { key: Record<string, string | null>; values: Record<string, string | null> }[]
    only_right: { key: Record<string, string | null>; values: Record<string, string | null> }[]
    differing: { key: Record<string, string | null>; columns: Record<string, { left: string | null; right: string | null }> }[]
  } | null
  identical: boolean
}

export interface CompareAnswer {
  view: 'compare'; exit_code: number
  document: { data?: CompareData | null; diagnostics?: { code: string; message?: string; found?: string }[]; errors?: string[] }
}

/** The form of a comparison. */
export interface CompareForm {
  connection: string; table: string; against: string; againstSchema: string; againstConnection: string; key: string; columns: string; excludeColumns: string; showValues: boolean; limit: string
}

export const EMPTY_COMPARE: CompareForm = { connection: '', table: '', against: '', againstSchema: '', againstConnection: '', key: '', columns: '', excludeColumns: '', showValues: false, limit: '' }

/** The most sample rows of each kind of difference the task answers: the file the task itself reads it from. */
export const MAX_SAMPLE_ROWS: number = limits.maxSampleRows

/** Why the form cannot be run, or null. */
export function compareProblem(f: CompareForm): string | null {
  if (f.connection === '') return 'Choose the connection of the table.'
  if (!/^[^.\s]+\..+$/.test(f.table.trim())) return 'Name the table as schema_name.table_name.'
  if (!f.against.trim() && !f.againstSchema.trim() && !f.againstConnection) return 'Say what it is compared with: another table, schema or connection.'
  if (f.against.trim() && f.againstSchema.trim()) return 'Name the other table or the other schema, not both.'
  if (f.showValues && f.limit !== '' && !(/^\d+$/.test(f.limit) && Number(f.limit) >= 1 && Number(f.limit) <= MAX_SAMPLE_ROWS)) return `The number of sample rows is 1 to ${MAX_SAMPLE_ROWS}, or blank for the default.`
  return null
}

/** The task's inputs: only what is set, `show_values` only when ticked. */
export function compareInputs(f: CompareForm): Record<string, string> {
  const inputs: Record<string, string> = { connection: f.connection, table: f.table.trim() }
  const set = (name: string, value: string) => { if (value.trim()) inputs[name] = value.trim() }
  set('against', f.against); set('against_schema', f.againstSchema); set('against_connection', f.againstConnection)
  set('key', f.key); set('columns', f.columns); set('exclude_columns', f.excludeColumns)
  if (f.showValues) { inputs.show_values = 'true'; set('limit', f.limit) }
  return inputs
}
