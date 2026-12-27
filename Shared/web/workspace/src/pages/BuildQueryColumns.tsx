import { useState } from 'react'
import { useMutation } from '@tanstack/react-query'
import { ErrorBanner } from '@dbdatakit/shell'
import { workspaceApi, type BuildColumnType } from '../api'
import type { DescribedColumn } from '../authoringReads'
import { CATALOG_CACHE_FILE } from '../catalogCache'
import { nativeSqlPath, writeModelColumns, type NativeModel } from '../build/nativeModel'
import { useDraft, useDraftFile, type Draft } from '../draft'
import { QueryDescribe } from './AuthoringReads'
import { ChannelPicker, useChannelChoice } from './CatalogRefresh'

/**
 * **Query columns** of a `native` model: **Describe columns** has the Runner's built-in `describe` read the query's columns in the channel picked, with the login that channel binds (the query is described, never run),
 * and **Use these columns** writes them into the model's `columns:` with the logical type each engine type has (`model columns`), as an unsaved edit of the file.
 * Design: docs/authoring-metadata.md#a-build-project
 */
export function BuildQueryColumns({ path, text, onText, model, connections }: { path: string; text: string; onText: (text: string) => void; model: NativeModel; connections: readonly string[] }) {
  const draft = useDraft()
  const beside = useDraftFile(model.query === null && draft.paths.includes(nativeSqlPath(path)) ? nativeSqlPath(path) : null)
  const sql = model.query ?? beside.text ?? ''
  const named = model.connections.find((c) => connections.includes(c)) ?? (connections.length === 1 ? connections[0] : undefined)
  const [picked, setPicked] = useState('')
  const connection = picked || named || ''
  return (
    <div className="card" style={{ marginTop: 10, padding: 10 }} data-testid="wsp-build-query-columns">
      <strong>Query columns</strong>
      <div className="row" style={{ gap: 8, alignItems: 'center', flexWrap: 'wrap', marginTop: 4 }}>
        <label className="hint" htmlFor="wsp-build-query-connection">Connection</label>
        <select id="wsp-build-query-connection" className="input" value={connection} onChange={(e) => setPicked(e.target.value)} data-testid="wsp-build-query-connection">
          {connection === '' && <option value="">Choose the connection the model lives on</option>}
          {connections.map((c) => <option key={c} value={c}>{c}</option>)}
        </select>
      </div>
      {sql.trim() === '' && <p className="hint" data-testid="wsp-build-query-empty">The model has no query yet: write it in <code>kind.native.query</code> or in <code>{nativeSqlPath(path)}</code>.</p>}
      {connection !== '' && sql.trim() !== '' && <Describe key={connection} draft={draft} connection={connection} sql={sql} text={text} onText={onText} />}
    </div>
  )
}

function Describe({ draft, connection, sql, text, onText }: { draft: Draft; connection: string; sql: string; text: string; onText: (text: string) => void }) {
  const cache = useDraftFile(CATALOG_CACHE_FILE)
  const choice = useChannelChoice(draft.project, connection, cache.text)
  const bound = choice.channels.data?.channels.some((c) => c.channel === choice.channel && c.bound) ?? false
  const use = useMutation<BuildColumnType[], Error, DescribedColumn[]>({
    mutationFn: async (columns) => (await workspaceApi.modelColumns(draft.project, draft.id, connection, columns)).columns,
    onSuccess: (columns) => { if (columns.some((c) => c.type !== null)) onText(writeModelColumns(text, columns)) },
  })
  if (choice.workspace === null) return <span className="hint" data-testid="wsp-build-query-unavailable">A description runs on a Runner and is asked through the console: open this draft from the console's Workspace screens.</span>
  const left = use.data?.filter((c) => c.type === null) ?? []
  return (
    <div className="stack" style={{ gap: 6, marginTop: 6 }}>
      <ChannelPicker {...choice.picker} canEdit={draft.canEdit} />
      {bound
        ? <QueryDescribe project={draft.project} connection={connection} runner={choice.runner} channel={choice.channel} sql={sql} onColumns={(columns) => use.mutate(columns)} canEdit={draft.canEdit} />
        : <span className="hint" data-testid="wsp-build-query-pick">Pick a channel that binds the slot of {connection} to describe the query there.</span>}
      <ErrorBanner error={use.error} />
      {left.length > 0 && <div className="hint" data-testid="wsp-build-query-left">Left out of <code>columns:</code>, with no logical type: {left.map((c) => `${c.name} (${c.reason})`).join(', ')}. Cast it in the query.</div>}
    </div>
  )
}
