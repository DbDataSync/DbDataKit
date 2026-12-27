import { useQuery } from '@tanstack/react-query'
import { Link } from 'react-router-dom'
import { ErrorBanner } from '@dbdatakit/shell'
import { workspaceApi, type SupportMatrix } from '../api'

/** The docs page of the whole matrix, the one Build's catalog generates. */
export const MATRIX_DOCS = '/docs/build/reference/matrix'

/** The support matrix of a Build project, drawn without a query so a test can render it: the targets as columns, a row per construct, each cell's note under its status. */
export function BuildSupportView({ matrix }: { matrix: SupportMatrix }) {
  return (
    <div data-testid="wsp-build-support">
      <p className="hint">How each engine of this project's connections supports each construct of DuckDB's SQL. <Link to={MATRIX_DOCS} data-testid="wsp-build-support-docs">The whole matrix</Link> and its rewrites are in Build's docs.</p>
      {matrix.others.length > 0 && <p className="hint" data-testid="wsp-build-support-others">Not in the matrix, because Build builds nothing for them: {matrix.others.map((o) => `${o.name} (${o.engine})`).join(', ')}.</p>}
      {matrix.targets.length === 0
        ? <p data-testid="wsp-build-support-none">The project has no connection of an engine Build builds on.</p>
        : (
          <table className="table">
            <thead><tr><th>Construct</th>{matrix.targets.map((t) => <th key={t} data-testid="wsp-build-support-target">{t}</th>)}</tr></thead>
            <tbody>
              {matrix.constructs.map((row) => (
                <tr key={row.construct} data-testid="wsp-build-support-row" data-construct={row.construct}>
                  <td className="mono">{row.construct}</td>
                  {row.cells.map((cell, i) => <td key={i}>{cell.status}{cell.note && <div className="hint">{cell.note}</div>}</td>)}
                </tr>
              ))}
            </tbody>
          </table>
        )}
    </div>
  )
}

/** The Support tab of a Build project (`matrix show`): the matrix follows the saved connections of the draft. */
export function BuildSupportPanel({ project, id }: { project: string; id: string }) {
  const matrix = useQuery({ queryKey: ['wsp', project, id, 'matrix'], queryFn: () => workspaceApi.matrix(project, id) })
  if (matrix.error) return <ErrorBanner error={matrix.error} />
  return matrix.data ? <BuildSupportView matrix={matrix.data} /> : <p className="hint">Loading...</p>
}
