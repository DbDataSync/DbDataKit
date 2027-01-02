import { Field } from '@dbdatakit/shell'
import type { SourceColumnConfig, SourceMismatch, SourceTableSpec } from '../types'

/** What a source's rows carry in the source column: its own name, else its connection's, else the replication's source connection. */
export function sourceNameOf(source: SourceTableSpec, inheritedConnection: string | null): string {
  return source.name?.trim() || source.connectionName || inheritedConnection || ''
}

/** The problems that stop a mapping of these sources from saving, in the words the engine uses; empty when there are none. */
export function sourcesProblems(sources: SourceTableSpec[], sourceColumn: SourceColumnConfig | null | undefined, inheritedConnection: string | null): string[] {
  const problems: string[] = []
  if (sources.length > 1 && !sourceColumn?.name.trim()) problems.push('A mapping of several sources needs a source column to tell their rows apart.')
  const seen = new Set<string>()
  for (const source of sources) {
    const name = sourceNameOf(source, inheritedConnection)
    if (!name) problems.push('Each source needs a name or a connection.')
    else if (seen.has(name.toLowerCase())) problems.push(`Two sources are named '${name}'.`)
    seen.add(name.toLowerCase())
  }
  return problems
}

/** The mapping with one more source, a copy of the last one's schema and table to edit (the next database usually names its table alike). */
export function withSourceAdded(sources: SourceTableSpec[], sourceColumn: SourceColumnConfig | null | undefined): { sources: SourceTableSpec[]; sourceColumn: SourceColumnConfig | null } {
  const last = sources[sources.length - 1]
  const added: SourceTableSpec = { connectionName: null, database: null, schema: last?.schema ?? '', table: last?.table ?? '', filter: null, query: null, name: '' }
  return { sources: [...sources, added], sourceColumn: sourceColumn ?? { name: 'source_name' } }
}

/**
 * The mapping's sources past the first, and the source column that tells their rows apart. One table can be filled from several databases, each a
 * connection with its own schema and table name; every source is read in its turn, its rows written with its name in the source column, which leads
 * the target's key. A pass of one source replaces only the rows with its name. The first source is edited in the source side above; its name and
 * the others' are edited here. It also says what a source whose table does not match does.
 * Design: DbDataSync/docs/replication-concepts.md#many-sources-into-one-table
 */
export function SourcesCard({ sources, sourceColumn, connections, inheritedConnection, onChange, onMismatch, onMismatchChange, editable = true }: {
  sources: SourceTableSpec[]
  sourceColumn: SourceColumnConfig | null | undefined
  connections: { name: string }[]
  inheritedConnection: string | null
  onChange: (next: { sources: SourceTableSpec[]; sourceColumn: SourceColumnConfig | null }) => void
  onMismatch?: SourceMismatch | null
  /** Called with undefined for `fail`, so the file does not state the default. */
  onMismatchChange: (next: SourceMismatch | undefined) => void
  editable?: boolean
}) {
  const many = sources.length > 1
  const column = sourceColumn ?? null
  const setAt = (index: number, next: SourceTableSpec) => onChange({ sources: sources.map((s, i) => (i === index ? next : s)), sourceColumn: column })
  const remove = (index: number) => {
    const rest = sources.filter((_, i) => i !== index)
    // back to one source: the column is kept only when the person set one up on purpose, which a later save can still drop
    onChange({ sources: rest, sourceColumn: column })
  }
  const problems = sourcesProblems(sources, column, inheritedConnection)

  return (
    <div className="card" data-testid="sources-card">
      <div className="card-head">
        <span className="card-title">Sources</span>
        <span className="card-note">{many ? `${sources.length} sources into one table` : 'one source; add another database that holds the same table'}</span>
      </div>
      <div className="card-body" style={{ gap: 8 }}>
        {(many || column) && (
          <div className="row" style={{ gap: 12, flexWrap: 'wrap' }}>
            <Field label="Source column">
              <input className="mono" value={column?.name ?? ''} disabled={!editable} data-testid="source-column-name"
                onChange={(e) => onChange({ sources, sourceColumn: { ...column, name: e.target.value } })} />
            </Field>
            <Field label="Its type in the target">
              <input className="mono" value={column?.type ?? ''} placeholder="text of 128 characters" disabled={!editable} data-testid="source-column-type"
                onChange={(e) => onChange({ sources, sourceColumn: { name: column?.name ?? '', type: e.target.value || null } })} />
            </Field>
            {!many && column && editable && (
              <button type="button" className="btn-link quiet" data-testid="source-column-remove" onClick={() => onChange({ sources, sourceColumn: null })}>No source column</button>
            )}
          </div>
        )}
        {(many || column) && (
          <table className="table" data-testid="sources-table">
            <thead><tr><th>Name</th><th>Connection</th><th>Schema</th><th>Table</th><th /></tr></thead>
            <tbody>
              {sources.map((source, i) => (
                <tr key={i} data-testid={`source-row-${i}`}>
                  <td>
                    <input className="mono" value={source.name ?? ''} placeholder={source.connectionName || inheritedConnection || ''} disabled={!editable}
                      data-testid={`source-name-${i}`} onChange={(e) => setAt(i, { ...source, name: e.target.value || null })} />
                  </td>
                  {i === 0
                    ? <td colSpan={3} className="hint">as in the source side above</td>
                    : <>
                      <td>
                        <select value={source.connectionName ?? ''} disabled={!editable} data-testid={`source-connection-${i}`}
                          onChange={(e) => setAt(i, { ...source, connectionName: e.target.value || null })}>
                          <option value="">{inheritedConnection ? `the replication's (${inheritedConnection})` : 'choose a connection'}</option>
                          {connections.map((c) => <option key={c.name} value={c.name}>{c.name}</option>)}
                        </select>
                      </td>
                      <td><input className="mono" value={source.schema} disabled={!editable} data-testid={`source-schema-${i}`} onChange={(e) => setAt(i, { ...source, schema: e.target.value })} /></td>
                      <td><input className="mono" value={source.table} disabled={!editable} data-testid={`source-table-${i}`} onChange={(e) => setAt(i, { ...source, table: e.target.value })} /></td>
                    </>}
                  <td>
                    {i > 0 && editable && (
                      <button type="button" className="btn-link quiet" data-testid={`source-remove-${i}`} onClick={() => remove(i)}>Remove</button>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
        {problems.map((p) => <span key={p} className="hint error" data-testid="sources-problem">{p}</span>)}
        <Field label="A source whose table does not match">
          <select value={onMismatch ?? 'fail'} disabled={!editable} data-testid="source-on-mismatch"
            onChange={(e) => onMismatchChange(e.target.value === 'skip' ? 'skip' : undefined)}>
            <option value="fail">stops the run</option>
            <option value="skip">is left out, with a warning</option>
          </select>
        </Field>
        <span className="hint">A source does not match when its table is not there or lacks a mapped column that has no default.</span>
        {editable && (
          <div>
            <button type="button" className="btn btn-sm" data-testid="source-add" onClick={() => onChange(withSourceAdded(sources, column))}>Add a source</button>
          </div>
        )}
      </div>
    </div>
  )
}
