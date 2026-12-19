import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ErrorBanner } from '@dbdatakit/shell'
import { runnerApi, type LimitValues } from '../api'
import { limitRows, limitsOf, placeholderOf, type LimitRow } from '../limits'

export interface TaskLimitsViewProps {
  /** The rows as typed; null while the limits are not known. */
  rows: LimitRow[] | null
  builtIn: LimitValues
  /** True when the rows differ from what the runner holds. */
  changed: boolean
  canEdit: boolean
  saving: boolean
  /** The runner's refusal of the limits last saved. */
  error: unknown
  onRow: (index: number, row: LimitRow) => void
  onAddPackage: () => void
  onSave: () => void
}

const fields: { field: 'timeout' | 'memory' | 'cpu'; label: string }[] = [
  { field: 'timeout', label: 'Time' },
  { field: 'memory', label: 'Memory (MiB)' },
  { field: 'cpu', label: 'CPU (cores)' },
]

/**
 * The limits of the group's tasks without their calls (`limits` of its `runner.yaml`): the default a task gets when its manifest asks for nothing, the
 * ceiling no ask goes over, and a package's own ceiling, each with time, memory and CPU. Hook-free so a test can draw it and press its buttons.
 */
export function TaskLimitsView(p: TaskLimitsViewProps) {
  if (p.rows === null) return null
  const rows = p.rows
  const checked = limitsOf(rows)
  const problem = 'problem' in checked ? checked.problem : null
  return (
    <div style={{ marginTop: 16 }} data-testid="runner-limits">
      <div><strong>Limits of the tasks</strong></div>
      <div className="hint">
        A task gets what its manifest asks, lowered to the ceiling (or its package's own), and the default when it asks for nothing; the run's log says when an ask was lowered.
        The sandbox's own ceiling on the machine still applies. A change applies to the next run.
      </div>
      <table className="table" style={{ marginTop: 8 }}>
        <thead><tr><th /> {fields.map(f => <th key={f.field}>{f.label}</th>)}</tr></thead>
        <tbody>
          {rows.map((row, i) => (
            <tr key={i} data-testid="runner-limits-row" data-key={row.key} data-name={row.name}>
              <td>
                {row.key === 'package'
                  ? <input className="input" placeholder="package" value={row.name} disabled={!p.canEdit || p.saving} onChange={e => p.onRow(i, { ...row, name: e.target.value })} data-testid="runner-limits-package" />
                  : row.key === 'default' ? 'Default' : 'Ceiling'}
              </td>
              {fields.map(f => (
                <td key={f.field}>
                  <input className="input" value={row[f.field]} placeholder={placeholderOf(row, f.field, p.builtIn, rows)} disabled={!p.canEdit || p.saving}
                    onChange={e => p.onRow(i, { ...row, [f.field]: e.target.value })} data-testid={`runner-limits-${f.field}`} />
                </td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
      <div className="row" style={{ gap: 12, marginTop: 8 }}>
        <button type="button" className="btn" disabled={!p.canEdit || p.saving} onClick={p.onAddPackage} data-testid="runner-limits-add">Add a package</button>
        <button type="button" className="btn" disabled={!p.canEdit || p.saving || !p.changed || problem !== null} onClick={p.onSave} data-testid="runner-limits-save">Save</button>
        {!p.canEdit && <span className="hint">Changing it needs the admin role on this server.</span>}
      </div>
      {problem && <div className="hint" data-testid="runner-limits-problem">{problem}</div>}
      <ErrorBanner error={p.error} />
    </div>
  )
}

/** The limits of the group's tasks, written into its `runner.yaml` by the runner in the administrator's name. */
export function TaskLimits({ canEdit }: { canEdit: boolean }) {
  const client = useQueryClient()
  const settings = useQuery({ queryKey: ['runner', 'settings'], queryFn: runnerApi.settings, refetchInterval: 10000 })
  const [draft, setDraft] = useState<LimitRow[] | null>(null)
  const save = useMutation({
    mutationFn: runnerApi.setLimits,
    onSuccess: () => { setDraft(null); void client.invalidateQueries({ queryKey: ['runner'] }) },
  })
  if (!settings.data) return null
  const held = limitRows(settings.data.limits)
  const rows = draft ?? held
  const checked = limitsOf(rows)
  return (
    <TaskLimitsView
      rows={rows} builtIn={settings.data.limits_built_in ?? {}} canEdit={canEdit} saving={save.isPending} error={save.error}
      changed={draft !== null && JSON.stringify(limitsOf(held)) !== JSON.stringify(checked)}
      onRow={(i, row) => setDraft(rows.map((r, j) => (j === i ? row : r)))}
      onAddPackage={() => setDraft([...rows, { key: 'package', name: '', timeout: '', memory: '', cpu: '' }])}
      onSave={() => { if ('limits' in checked) save.mutate(checked.limits) }}
    />
  )
}
