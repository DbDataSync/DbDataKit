import { useMemo, useState } from 'react'
import { TableFileEditor } from '@dbdatakit/data-grid/table-file'
import { CodeEditor } from '@dbdatakit/shell'
import { useDraftFile } from '../draft'
import { tableFileOf } from '../editors'
import { buildModelColumns, buildModelPathOf, storeEntityColumns, storeModelPathOf } from '../tableModel'
import { PROJECT_KIND } from '../projectKinds'

export type TableFileMode = 'grid' | 'yaml'

export interface TableFileViewProps {
  path: string
  /** The table the file holds (`schema.table`) and whether it is a sample or a seed. */
  table: string
  folder: 'samples' | 'seeds'
  text: string
  onText: (text: string) => void
  readOnly: boolean
  /** The model file that declares the table, and its text, when the project has one. */
  modelPath: string | null
  modelText: string | null
  mode: TableFileMode
  onMode: (mode: TableFileMode) => void
  onOpen?: (path: string) => void
  /** The project's kind: a store project's table is an entity of a model, a build project's a model of its own. */
  kind?: string
}

/**
 * A table file of a draft (a sample's or a seed's rows) in the shared grid or as YAML, two views of one text. In the grid a person pastes a range from
 * a spreadsheet or types the cells, and each cell is checked against its column's type: the type of the model that declares the table, or the file's
 * own typed `columns`. The columns and the hints are edited in the YAML. Design: Shared/src/DbDataKit.SampleData/README.md#table-files
 */
export function TableFileView(p: TableFileViewProps) {
  const model = useMemo(() => (p.modelText ? (p.kind === PROJECT_KIND.store ? storeEntityColumns(p.modelText, p.table.slice(p.table.indexOf('.') + 1)) : buildModelColumns(p.modelText)) : null), [p.modelText, p.kind, p.table])
  const what = p.folder === 'seeds' ? 'The seed rows of' : 'The sample rows of'
  return (
    <div data-testid="wsp-table-file" data-mode={p.mode} data-table={p.table}>
      <div className="hint" style={{ marginBottom: 8 }} data-testid="wsp-table-file-summary">
        {what} <span className="mono">{p.table}</span>.{' '}
        {model && p.modelPath
          ? <>The columns' types come from the model {p.onOpen ? <button type="button" className="btn-link mono" data-testid="wsp-table-file-model" onClick={() => p.onOpen!(p.modelPath!)}>{p.modelPath}</button> : <span className="mono">{p.modelPath}</span>}.</>
          : <>No model of the project declares the columns, so they are typed by the file's <span className="mono">columns</span> (<span className="mono">{'{name, type}'}</span>).</>}
      </div>
      <div className="subtabbar" data-testid="wsp-table-file-modes" style={{ marginBottom: 10 }}>
        <button type="button" className={`subtab ${p.mode === 'grid' ? 'active' : ''}`} data-testid="wsp-mode-grid" onClick={() => p.onMode('grid')}>Grid</button>
        <button type="button" className={`subtab ${p.mode === 'yaml' ? 'active' : ''}`} data-testid="wsp-mode-yaml" onClick={() => p.onMode('yaml')}>YAML</button>
      </div>
      {p.mode === 'grid'
        ? <TableFileEditor text={p.text} onText={p.onText} model={model} readOnly={p.readOnly} />
        : <div data-testid="wsp-yaml"><CodeEditor value={p.text} language="yaml" readOnly={p.readOnly} onChange={p.onText} minLines={14} maxLines={30} testId="wsp-code" /></div>}
    </div>
  )
}

/** The view wired to the draft: the model file that declares the table is read from the draft (a build project's model, or the store model whose entity the table is), the grid shown first. */
export function TableFileFileEditor({ kind, path, paths, text, onText, readOnly, onOpen }: { kind: string | undefined; path: string; paths: readonly string[]; text: string; onText: (text: string) => void; readOnly: boolean; onOpen?: (path: string) => void }) {
  const [mode, setMode] = useState<TableFileMode>('grid')
  const found = tableFileOf(kind, path)
  const modelPath = found && kind === PROJECT_KIND.build ? buildModelPathOf(found.table, paths) : found && kind === PROJECT_KIND.store ? storeModelPathOf(found.table, paths) : null
  const model = useDraftFile(modelPath)
  if (!found) return null
  return (
    <TableFileView path={path} table={found.table} folder={found.folder} text={text} onText={onText} readOnly={readOnly}
      modelPath={modelPath} modelText={modelPath ? model.text ?? null : null} mode={mode} onMode={setMode} onOpen={onOpen} kind={kind} />
  )
}
