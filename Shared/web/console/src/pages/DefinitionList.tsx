import type { LineageGraphDoc } from '@dbdatakit/visuals'
import type { LineageDefinition } from '../api'
import { definitionsFor, deploymentOf, reportsLine, tableLabel } from '../lineage'

export interface DefinitionListProps {
  graph: LineageGraphDoc
  definitions: LineageDefinition[]
  /** The card selected in the graph: only the definitions that read or write it are listed. */
  selected: string | null
  onSelect: (id: string) => void
}

/**
 * The nodes of the dependency graph below the drawing: each definition that runs (a Build model, a replication mapping, an entity model), with the tables it reads and the tables it writes. A table two of them
 * name is one card of the graph, and choosing a table here chooses that card.
 */
export function DefinitionList({ graph, definitions, selected, onSelect }: DefinitionListProps) {
  if (definitions.length === 0) return null
  const shown = definitionsFor(definitions, selected)
  const table = (id: string) => (
    <button type="button" className="btn btn-sm" title={id} onClick={() => onSelect(id)} data-testid={`lineage-definition-table-${id}`}>{tableLabel(graph, id)}</button>
  )
  return (
    <div className="card" style={{ marginTop: 14 }} data-testid="lineage-definitions">
      <div className="card-body">
        <strong>{selected ? `Nodes that read or write ${tableLabel(graph, selected)}` : 'Nodes'}</strong>
        {shown.length === 0 && <span className="hint" data-testid="lineage-definitions-none">No node reads or writes it.</span>}
        {shown.map((d) => (
          <div key={d.id} data-testid={`lineage-definition-${d.id}`}>
            <div>
              <span className="hint">{d.kind}</span> <strong title={d.id}>{d.project} / {d.name}</strong> <span className="hint">{deploymentOf(d)}{reportsLine(d) && ` · ${reportsLine(d)}`}</span>
            </div>
            {Object.entries(d.reads).map(([id, read]) => (
              <div key={id} className="row" style={{ gap: 8, alignItems: 'baseline', marginLeft: 12 }} data-testid="lineage-definition-read">
                <span className="hint">reads</span> {table(id)} <span className="mono">{(read.columns ?? read.attributes ?? []).join(', ')}</span>
              </div>
            ))}
            {Object.entries(d.writes).map(([id, write]) => (
              <div key={id} className="row" style={{ gap: 8, alignItems: 'baseline', marginLeft: 12, flexWrap: 'wrap' }} data-testid="lineage-definition-write">
                <span className="hint">writes</span> {table(id)}
                <span className="mono">{Object.entries(write.columns ?? {}).map(([name, type]) => `${name} ${type}`).join(', ')}</span>
                {write.key && write.key.length > 0 && <span className="hint">key {write.key.join(', ')}</span>}
              </div>
            ))}
          </div>
        ))}
      </div>
    </div>
  )
}
