import type { TableSpec } from '../types'

/** What a run calls a target: its own name, else its connection's, else the replication's target connection. */
export function targetNameOf(target: TableSpec, inheritedConnection: string | null): string {
  return target.name?.trim() || target.connectionName || inheritedConnection || ''
}

/** The problems that stop a mapping of these targets from saving, in the words the engine uses; empty when there are none. */
export function targetsProblems(targets: TableSpec[], inheritedConnection: string | null): string[] {
  const problems: string[] = []
  const seen = new Set<string>()
  for (const target of targets) {
    const name = targetNameOf(target, inheritedConnection)
    if (!target.table.trim()) problems.push('Each target needs a table.')
    if (!name) problems.push('Each target needs a name or a connection.')
    else if (seen.has(name)) problems.push(`Two targets are named '${name}'.`)
    seen.add(name)
  }
  return problems
}

/** The mapping with one more target, a copy of the last one's schema and table to edit (the next database usually names its table alike). */
export function withTargetAdded(targets: TableSpec[]): TableSpec[] {
  const last = targets[targets.length - 1]
  return [...targets, { connectionName: null, database: null, schema: last?.schema ?? '', table: last?.table ?? '', name: '' }]
}

/**
 * The mapping's targets past the first. One source can be written into several databases, each a connection with its own schema and table name;
 * each pair of a source and a target runs from its own position, so a target that fails does not hold the others back. The first target is edited
 * in the target side above; its name and the others' are edited here.
 * Design: DbDataSync/docs/replication-concepts.md#one-source-into-several-targets
 */
export function TargetsCard({ targets, connections, inheritedConnection, onChange, editable = true }: {
  targets: TableSpec[]
  connections: { name: string }[]
  inheritedConnection: string | null
  onChange: (next: TableSpec[]) => void
  editable?: boolean
}) {
  const many = targets.length > 1
  const setAt = (index: number, next: TableSpec) => onChange(targets.map((t, i) => (i === index ? next : t)))
  const remove = (index: number) => onChange(targets.filter((_, i) => i !== index))
  const problems = many ? targetsProblems(targets, inheritedConnection) : []

  return (
    <div className="card" data-testid="targets-card">
      <div className="card-head">
        <span className="card-title">Targets</span>
        <span className="card-note">{many ? `${targets.length} targets, each from its own position` : 'one target; add another database to write the same rows into'}</span>
      </div>
      <div className="card-body" style={{ gap: 8 }}>
        {many && (
          <table className="table" data-testid="targets-table">
            <thead><tr><th>Name</th><th>Connection</th><th>Schema</th><th>Table</th><th /></tr></thead>
            <tbody>
              {targets.map((target, i) => (
                <tr key={i} data-testid={`target-row-${i}`}>
                  <td>
                    <input className="mono" value={target.name ?? ''} placeholder={target.connectionName || inheritedConnection || ''} disabled={!editable}
                      data-testid={`target-name-${i}`} onChange={(e) => setAt(i, { ...target, name: e.target.value || null })} />
                  </td>
                  {i === 0
                    ? <td colSpan={3} className="hint">as in the target side above</td>
                    : <>
                      <td>
                        <select value={target.connectionName ?? ''} disabled={!editable} data-testid={`target-connection-${i}`}
                          onChange={(e) => setAt(i, { ...target, connectionName: e.target.value || null })}>
                          <option value="">{inheritedConnection ? `the replication's (${inheritedConnection})` : 'choose a connection'}</option>
                          {connections.map((c) => <option key={c.name} value={c.name}>{c.name}</option>)}
                        </select>
                      </td>
                      <td><input className="mono" value={target.schema} disabled={!editable} data-testid={`target-schema-${i}`} onChange={(e) => setAt(i, { ...target, schema: e.target.value })} /></td>
                      <td><input className="mono" value={target.table} disabled={!editable} data-testid={`target-table-${i}`} onChange={(e) => setAt(i, { ...target, table: e.target.value })} /></td>
                    </>}
                  <td>
                    {i > 0 && editable && (
                      <button type="button" className="btn-link quiet" data-testid={`target-remove-${i}`} onClick={() => remove(i)}>Remove</button>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
        {problems.map((p) => <span key={p} className="hint error" data-testid="targets-problem">{p}</span>)}
        {many && <span className="hint">A target past the first has its columns read from its own catalog when a run writes it.</span>}
        {editable && (
          <div>
            <button type="button" className="btn btn-sm" data-testid="target-add" onClick={() => onChange(withTargetAdded(targets))}>Add a target</button>
          </div>
        )}
      </div>
    </div>
  )
}
