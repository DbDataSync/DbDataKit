import { useEffect, useState, type ReactNode } from 'react'
import { StoreClientProvider, useLoad, useStoreClient } from './context'
import { EditGrid, GridView, emptyRow, gridProblems, pasteInto, type CellText } from '@dbdatakit/data-grid'
import { columnOf, draftChange, gridRowsOf, keylessRows, keyOf, pastedKeys, pastedRows, pastePlan, rowIdOf, shownAttributes, titleOf, toInput, KEY_NEEDED } from './fields'
import { DraftBannerView, ErrorNote, FormView, HistoryView, InstancePickerView, ViolationList } from './views'
import { StoreError, type ApplyResult, type AttributeSchema, type EntitySchema, type ModelSchema, type RowValues, type StoredRow, type Violation } from './types'

/** The controls: each reads and writes through the nearest StoreClientProvider, and nothing else of the host. */

export function useSchema(model: string) {
  const client = useStoreClient()
  return useLoad(() => client.schema(model), [client, model])
}

export function entityOf(schema: ModelSchema | undefined, name: string): EntitySchema | undefined {
  return schema?.entities.find((e) => e.name === name)
}

export interface EntityGridProps {
  model: string
  entity: string
  pageSize?: number
  selected?: RowValues | null
  onSelect?: (row: StoredRow) => void
  columns?: string[]
  /** Changes when the host wrote something, to read the page again. */
  refresh?: number
  /** Called with the cells of a range pasted from a spreadsheet while the grid has the focus. */
  onPaste?: (cells: string[][]) => void
}

/**
 * A page of an entity's rows, in key order, with paging, in data-grid's `GridView`: the attributes as columns, the key as the row's id, and the
 * `sui-` class names and test ids (`sui-grid`, `sui-row`) the Store's styles and stories use.
 */
export function EntityGrid({ model, entity, pageSize = 25, selected, onSelect, columns, refresh = 0, onPaste }: EntityGridProps) {
  const client = useStoreClient()
  const schema = useSchema(model)
  const [offset, setOffset] = useState(0)
  const page = useLoad(() => client.rows(model, entity, { limit: pageSize, offset }), [client, model, entity, pageSize, offset, refresh])
  const e = entityOf(schema.data, entity)
  if (schema.error || page.error) return <ErrorNote error={schema.error ?? page.error} />
  if (!e || !page.data) return <div className="sui-loading" aria-busy="true">Loading…</div>
  const rows = page.data.rows
  return (
    <GridView columns={shownAttributes(e, columns).map(columnOf)} rows={gridRowsOf(e, rows)} offset={offset} limit={pageSize} selected={selected ? rowIdOf(e, selected) : null}
      onSelect={onSelect ? (_, index) => onSelect(rows[index]!) : undefined} onPage={setOffset} onPaste={onPaste} prefix="sui" />
  )
}

export interface RowFormProps {
  model: string
  entity: string
  /** The row to edit; null for a new one. */
  row: StoredRow | null
  readOnly?: boolean
  /** Called when the write has gone through; `result.waiting` when it was kept for approval instead of applied. */
  onSaved?: (result?: ApplyResult) => void
  onCancel?: () => void
  /** Offers Delete on an existing row. */
  allowDelete?: boolean
}

function initialText(entity: EntitySchema, row: StoredRow | null) {
  return Object.fromEntries(entity.attributes.map((a) => [a.name, row ? toInput(a, row.values[a.name]) : a.kind === 'boolean' ? '' : '']))
}

/** A form made from the model: a control for each attribute, the key fixed once the row exists, the server's refusals shown against the attribute they name. */
export function RowForm({ model, entity: entityName, row, readOnly, onSaved, onCancel, allowDelete }: RowFormProps) {
  const client = useStoreClient()
  const schema = useSchema(model)
  const entity = entityOf(schema.data, entityName)
  const [text, setText] = useState<Record<string, string>>({})
  const [problems, setProblems] = useState<Record<string, string>>({})
  const [violations, setViolations] = useState<Violation[]>([])
  const [error, setError] = useState<Error | null>(null)
  const [busy, setBusy] = useState(false)
  const rowId = row ? JSON.stringify(row.values) + row.version : 'new'
  useEffect(() => {
    if (entity) setText(initialText(entity, row))
    setProblems({}); setViolations([]); setError(null)
    // the form starts again when the row (or its version) changes
  }, [entity, rowId])

  if (schema.error) return <ErrorNote error={schema.error} />
  if (!entity) return <div className="sui-loading" aria-busy="true">Loading…</div>

  const send = async (change: Parameters<typeof client.apply>[1][number]) => {
    setBusy(true); setError(null); setViolations([])
    try { onSaved?.(await client.apply(model, [change])) }
    catch (e) {
      const failure = e instanceof Error ? e : new Error(String(e))
      setError(failure)
      if (failure instanceof StoreError) {
        setViolations(failure.violations)
        setProblems(Object.fromEntries(failure.violations.filter((v) => v.attribute).map((v) => [v.attribute!, v.message])))
      }
    } finally { setBusy(false) }
  }
  const submit = () => {
    const draft = draftChange(entity, row, text)
    setProblems(draft.problems)
    if (draft.change) void send(draft.change)
    else if (Object.keys(draft.problems).length === 0) onSaved?.()   // an update that changed nothing
  }
  const remove = () => { if (row) void send({ action: 'delete', entity: entity.name, key: keyOf(entity, row.values), expected_version: row.version }) }
  return (
    <FormView entity={entity} row={row} text={text} onText={(n, v) => setText((t) => ({ ...t, [n]: v }))} problems={problems} violations={violations} error={error} busy={busy} readOnly={readOnly}
      onSubmit={submit} onCancel={onCancel} onDelete={allowDelete ? remove : undefined} />
  )
}

/** The versions of a row, oldest first (an entity that keeps history). */
export function RowHistory({ model, entity: entityName, rowKey }: { model: string; entity: string; rowKey: RowValues }) {
  const client = useStoreClient()
  const schema = useSchema(model)
  const versions = useLoad(() => client.history(model, entityName, rowKey), [client, model, entityName, JSON.stringify(rowKey)])
  const e = entityOf(schema.data, entityName)
  if (schema.error || versions.error) return <ErrorNote error={schema.error ?? versions.error} />
  if (!e || !versions.data) return <div className="sui-loading" aria-busy="true">Loading…</div>
  return <HistoryView entity={e} versions={versions.data} />
}

/** Everything below reads and writes one instance of the models (null: the model's own copy). Takes the client from the provider above and scopes it. */
export function InstanceScope({ instance, children }: { instance: string | null; children: ReactNode }) {
  const client = useStoreClient()
  return <StoreClientProvider client={client.withInstance(instance)}>{children}</StoreClientProvider>
}

/** Everything below reads and writes in one draft of the models (null: the real data): reads show the draft on top of the data, writes are kept in the draft (plan 21 CH01). */
export function DraftScope({ draft, children }: { draft: string | null; children: ReactNode }) {
  const client = useStoreClient()
  return <StoreClientProvider client={client.withDraft(draft)}>{children}</StoreClientProvider>
}

/** The banner of the draft the client works in, with the buttons that discard it or submit it as a change request; nothing is drawn for the real data. `onChanged` runs after either, so the host reloads its rows. */
export function DraftBanner({ model, refresh = 0, canWrite = true, onChanged, waitingLink }: { model: string; refresh?: number; canWrite?: boolean; onChanged?: () => void; waitingLink?: (requestId: string) => ReactNode }) {
  const client = useStoreClient()
  const info = useLoad(() => client.draft(model), [client, model, refresh])
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<Error | null>(null)
  const [submitted, setSubmitted] = useState<string | null>(null)
  if (!client.draftId) return null
  const run = async (work: () => Promise<void>) => {
    setBusy(true); setError(null)
    try { await work(); info.reload(); onChanged?.() } catch (e) { setError(e instanceof Error ? e : new Error(String(e))) } finally { setBusy(false) }
  }
  const writes = info.data?.writes ?? []
  return (
    <>
      <DraftBannerView draft={client.draftId} writes={writes.length} stale={writes.filter((w) => !w.applies).length} busy={busy || info.loading} canWrite={canWrite}
        onDiscard={() => run(async () => { await client.discardDraft(model); setSubmitted(null) })}
        onSubmit={() => run(async () => { setSubmitted((await client.submitDraft(model)).id) })} />
      {submitted !== null && <div className="sui-notice" role="status" data-testid="sui-draft-submitted">The draft was sent as change request {submitted.slice(0, 8)}; its rows change when someone approves it. {waitingLink?.(submitted)}</div>}
      <ErrorNote error={error ?? info.error} />
    </>
  )
}

/** A picker of the instances of a model; nothing is drawn for a model that keeps one copy. */
export function InstancePicker({ model, value, onChange }: { model: string; value: string | null; onChange: (instance: string | null) => void }) {
  const client = useStoreClient()
  const list = useLoad(() => client.instances(model), [client, model])
  if (list.error) return <ErrorNote error={list.error} />
  if (!list.data) return null
  return <InstancePickerView list={list.data} value={value} onChange={onChange} />
}

export interface EntityEditorProps {
  model: string
  entity: string
  /** The instance shown (null: the model's own copy). With `onInstance`, the editor offers a picker; without it, the host chooses. */
  instance?: string | null
  onInstance?: (instance: string | null) => void
  /** Whether this person may change rows; the server decides in the end. */
  canWrite?: boolean
  pageSize?: number
  columns?: string[]
  /** Where to send a person whose write is waiting for approval: shown beside the notice (a link to the host's change requests). */
  waitingLink?: (requestId: string) => ReactNode
  /** Works in this draft (a preview's or a channel's, plan 21 CH01): rows show it on top of the data, a banner says so and offers to discard it or submit it as a change request. */
  draft?: string | null
}

/** The grid and the form together: pick a row to edit it or its history, or start a new one. The one control most hosts want. */
export function EntityEditor({ model, entity: entityName, instance = null, onInstance, canWrite = true, pageSize, columns, waitingLink, draft = null }: EntityEditorProps) {
  const picker = onInstance ? <InstancePicker model={model} value={instance} onChange={onInstance} /> : null
  return (
    <>
      {picker}
      <InstanceScope instance={instance}>
        <DraftScope draft={draft}>
          <EditorBody key={`${instance ?? 'default'}/${draft ?? ''}`} model={model} entity={entityName} canWrite={canWrite} pageSize={pageSize} columns={columns} waitingLink={waitingLink} />
        </DraftScope>
      </InstanceScope>
    </>
  )
}

function EditorBody({ model, entity: entityName, canWrite, pageSize, columns, waitingLink }: Pick<EntityEditorProps, 'model' | 'entity' | 'pageSize' | 'columns' | 'waitingLink'> & { canWrite: boolean }) {
  const schema = useSchema(model)
  const entity = entityOf(schema.data, entityName)
  const [selected, setSelected] = useState<StoredRow | null>(null)
  const [creating, setCreating] = useState(false)
  const [refresh, setRefresh] = useState(0)
  const [waiting, setWaiting] = useState<string | null>(null)
  const [pasted, setPasted] = useState<CellText[][] | null>(null)
  if (schema.error) return <ErrorNote error={schema.error} />
  if (!entity) return <div className="sui-loading" aria-busy="true">Loading…</div>
  const shown = shownAttributes(entity, columns)
  // `keep` holds the pasted rows that were not sent, which stay in the paste grid
  const done = (result?: ApplyResult, keep: CellText[][] | null = null) => { setSelected(null); setCreating(false); setPasted(keep); setRefresh((r) => r + 1); setWaiting(result?.waiting ? result.waiting.id : null) }
  const startPaste = (cells: string[][]) => { setSelected(null); setCreating(false); setPasted(pasteInto([], shown.map(columnOf), { row: 0, column: 0 }, cells).rows) }
  return (
    <div className="sui-editor">
      <div className="sui-main">
        <div className="sui-toolbar">
          <h2>{entity.title ?? entity.name}</h2>
          <span className="sui-actions">
            <button type="button" data-testid="sui-new" disabled={!canWrite} title={canWrite ? undefined : 'Changing rows needs the author or administrator role.'} onClick={() => { setSelected(null); setPasted(null); setCreating(true) }}>New</button>
            <button type="button" data-testid="sui-paste-open" disabled={!canWrite} title="Add rows copied from a spreadsheet" onClick={() => { setSelected(null); setCreating(false); setPasted([emptyRow(shown.map(columnOf))]) }}>Paste rows</button>
          </span>
          {!canWrite && <span className="sui-hint" data-testid="sui-readonly">Changing rows needs the author or administrator role.</span>}
        </div>
        <DraftBanner model={model} refresh={refresh} canWrite={canWrite} onChanged={() => { setSelected(null); setCreating(false); setRefresh((r) => r + 1) }} waitingLink={waitingLink} />
        {waiting !== null && (
          <div className="sui-notice" role="status" data-testid="sui-waiting">
            Not applied yet: your change was sent for approval{waiting ? ` as request ${waiting.slice(0, 8)}` : ''}. The rows change when someone approves it. {waitingLink?.(waiting)}
          </div>
        )}
        {pasted && <PasteRows model={model} entity={entity} attributes={shown} rows={pasted} onRows={setPasted} onSaved={done} onCancel={() => setPasted(null)} />}
        <EntityGrid model={model} entity={entityName} pageSize={pageSize} columns={columns} refresh={refresh} selected={selected ? keyOf(entity, selected.values) : null} onSelect={(r) => { setCreating(false); setPasted(null); setSelected(r) }}
          onPaste={canWrite ? startPaste : undefined} />
      </div>
      {(selected || creating) && (
        <aside className="sui-side">
          <RowForm model={model} entity={entityName} row={creating ? null : selected} readOnly={!canWrite} allowDelete={canWrite} onSaved={done} onCancel={() => { setSelected(null); setCreating(false) }} />
          {selected && entity.history !== 'none' && <RowHistory model={model} entity={entityName} rowKey={keyOf(entity, selected.values)} />}
        </aside>
      )}
    </div>
  )
}

/**
 * Rows pasted from a spreadsheet, before they are sent: the cells in the shared grid, each checked against its attribute's type, editable. Each row's key
 * is looked up: a row whose key exists updates that row on the version read here (a row changed since is refused by the Store, naming its key), the
 * others are inserts, and the button says how many of each, and how many values the updates clear, before anything is sent. A row without a key the
 * Store cannot fill is marked, left out and kept in the grid. The rest goes as one write (one change request when the model asks for approval). The
 * Store's rules still decide; a refusal is shown under the grid.
 */
function PasteRows({ model, entity, attributes, rows, onRows, onSaved, onCancel }: { model: string; entity: EntitySchema; attributes: AttributeSchema[]; rows: CellText[][]; onRows: (rows: CellText[][]) => void; onSaved: (result?: ApplyResult, keep?: CellText[][] | null) => void; onCancel: () => void }) {
  const client = useStoreClient()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<Error | null>(null)
  const [violations, setViolations] = useState<Violation[]>([])
  const columns = attributes.map(columnOf)
  const keyless = keylessRows(entity, attributes, rows)
  const read = gridProblems(columns, rows).size === 0 ? pastedRows(attributes, rows.filter((_, i) => !keyless.rows.has(i))) : null
  const keys = read ? pastedKeys(entity, read) : []
  const keysId = keys.map((k) => rowIdOf(entity, k)).join('\u0002')
  // the stored rows under the pasted keys, looked up again when the keys change; null while a lookup runs
  const [stored, setStored] = useState<{ id: string; rows: Map<string, StoredRow> } | null>(null)
  const [lookupError, setLookupError] = useState<Error | null>(null)
  // a refused write looks the keys up again, so the button counts against the rows stored now (a row changed since shows its new values)
  const [refusals, setRefusals] = useState(0)
  useEffect(() => {
    let live = true
    setLookupError(null)
    const timer = setTimeout(() => {
      void lookUp(client, model, entity, keys).then(
        (found) => { if (live) setStored({ id: keysId, rows: found }) },
        (e: unknown) => { if (live) setLookupError(e instanceof Error ? e : new Error(String(e))) })
    }, 250)
    return () => { live = false; clearTimeout(timer) }
  }, [client, model, entity, keysId, refusals])
  const plan = read && stored && stored.id === keysId ? pastePlan(entity, read, stored.rows) : null
  const add = async () => {
    if (!plan || plan.changes.length === 0) return
    setBusy(true); setError(null); setViolations([])
    try {
      const result = await client.apply(model, plan.changes)
      setStored(null)
      onSaved(result, keyless.rows.size > 0 ? rows.filter((_, i) => keyless.rows.has(i)).map((row) => [...row]) : null)
    }
    catch (e) {
      const failure = e instanceof Error ? e : new Error(String(e))
      setError(failure)
      if (failure instanceof StoreError) setViolations(failure.violations)
      setStored(null)
      setRefusals((n) => n + 1)
    } finally { setBusy(false) }
  }
  return (
    <div className="sui-paste" data-testid="sui-paste">
      <EditGrid columns={columns} rows={rows} onRows={onRows} problems={keyless.problems} />
      {keyless.hidden.length > 0 && <div className="sui-error" role="alert" data-testid="sui-paste-hidden-key">The grid does not show {keyless.hidden.map(titleOf).join(', ')}. {KEY_NEEDED}</div>}
      <ViolationList violations={violations} />
      <ErrorNote error={violations.length > 0 ? null : error ?? lookupError} />
      <div className="sui-actions">
        <button type="button" data-testid="sui-paste-add" disabled={busy || !plan || plan.changes.length === 0} onClick={() => void add()}>
          {plan && (plan.changes.length > 0 || keyless.rows.size === 0) ? pasteLabel(plan.inserts, plan.updates, plan.cleared) : read && !plan ? 'Checking keys…' : 'Add rows'}
        </button>
        {plan && plan.unchanged > 0 && <span className="sui-note" data-testid="sui-paste-unchanged">{plural(plan.unchanged, 'row is', 'rows are')} the same as stored</span>}
        {keyless.rows.size > 0 && <span className="sui-note" data-testid="sui-paste-keyless">{plural(keyless.rows.size, 'row has no key and is', 'rows have no key and are')} not sent</span>}
        <button type="button" data-testid="sui-paste-cancel" disabled={busy} onClick={onCancel}>Cancel</button>
      </div>
    </div>
  )
}

function plural(n: number, one: string, many: string) { return `${n} ${n === 1 ? one : many}` }

/** The paste button's words: what it adds, what it updates and how many values the updates clear. */
export function pasteLabel(inserts: number, updates: number, cleared = 0): string {
  if (inserts === 0 && updates === 0) return 'Nothing to change'
  const parts = [inserts > 0 ? `add ${plural(inserts, 'row', 'rows')}` : null, updates > 0 ? `update ${plural(updates, 'row', 'rows')}` : null, cleared > 0 ? `clearing ${plural(cleared, 'value', 'values')}` : null].filter(Boolean).join(', ')
  return parts.charAt(0).toUpperCase() + parts.slice(1)
}

/** The rows stored under the given keys, by `rowIdOf`, a few lookups at a time. */
async function lookUp(client: ReturnType<typeof useStoreClient>, model: string, entity: EntitySchema, keys: readonly RowValues[]): Promise<Map<string, StoredRow>> {
  const found = new Map<string, StoredRow>()
  for (let i = 0; i < keys.length; i += 8) {
    const batch = keys.slice(i, i + 8)
    const rows = await Promise.all(batch.map((key) => client.row(model, entity.name, key)))
    rows.forEach((row, j) => { if (row) found.set(rowIdOf(entity, batch[j]!), row) })
  }
  return found
}
