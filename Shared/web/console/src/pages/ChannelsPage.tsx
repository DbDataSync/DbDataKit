import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { channelsApi, ErrorBanner, releaseChannelsKey, useIsAdmin, useReleaseChannels, type ReleaseChannels } from '@dbdatakit/shell'
import { ConsoleShell } from '../ConsoleShell'
import { channelRows, channelsBody, channelsProblem, leavingWarning, productionNames, type ChannelRow } from '../channels'

export interface ChannelsViewProps {
  list: ReleaseChannels | undefined
  rows: ChannelRow[]
  canEdit: boolean
  busy: boolean
  dirty: boolean
  saved: boolean
  failure: unknown
  onChange: (rows: ChannelRow[]) => void
  onSave: () => void
  /** Saves again, going on with a list that leaves out a channel after the console's warning. */
  onConfirm: () => void
  onReset: () => void
}

/**
 * The install's channels list as the administrator edits it: each channel, whether it is production, and the production channel each other channel reads from. Saving writes `channels.yaml` in the console's
 * configuration repository in the person's name and sends it to every Gateway and Runner with its configuration folder. Hook-free so a test can draw it.
 * Design: docs/publishing.md#the-channels-list
 */
export function ChannelsView(p: ChannelsViewProps) {
  const problem = channelsProblem(p.rows)
  const production = productionNames(p.rows)
  const leaving = leavingWarning(p.failure)
  const set = (i: number, change: Partial<ChannelRow>) => p.onChange(p.rows.map((r, j) => (j === i ? { ...r, ...change } : r)))
  const grid = { gridTemplateColumns: '2fr 1fr 2fr 0.8fr', gap: 14 } as const
  return (
    <div data-testid="channels-view">
      {p.list?.problem && <div className="banner error" role="alert" data-testid="channels-file-problem"><span className="mark">!</span><span>{p.list.problem} Until it reads, the console refuses each action that needs the list, and each Gateway and Runner keeps the list it last received. The rows below are a new install's list; saving them replaces the file.</span></div>}
      {p.list?.is_default && <div className="hint" data-testid="channels-default">This is a new install's list: no channels.yaml is saved yet. Saving writes it.</div>}
      <div className="card flush" role="table" aria-label="Channels" data-testid="channels-rows">
        <div className="grid-head" role="row" style={grid}><span>Channel</span><span>Production</span><span>Reads from</span><span /></div>
        {p.rows.map((r, i) => (
          <div key={i} role="row" className="grid-row" style={grid} data-testid="channels-row" data-channel={r.name} data-production={r.production}>
            {p.canEdit
              ? <input className="input mono" aria-label="Channel name" value={r.name} onChange={(e) => set(i, { name: e.target.value })} data-testid="channels-name" />
              : <span className="mono">{r.name}</span>}
            <label className="row" style={{ gap: 4 }}>
              <input type="checkbox" checked={r.production} disabled={!p.canEdit} onChange={(e) => set(i, { production: e.target.checked, readsFrom: e.target.checked ? '' : r.readsFrom })} data-testid="channels-production" /> production
            </label>
            {r.production
              ? <span className="hint">itself</span>
              : p.canEdit
                ? (
                  <select className="input" aria-label="Reads from" value={r.readsFrom} onChange={(e) => set(i, { readsFrom: e.target.value })} data-testid="channels-reads-from">
                    <option value="">{production.length === 1 ? `${production[0]} (the only production channel)` : 'Choose a production channel'}</option>
                    {production.map((n) => <option key={n} value={n}>{n}</option>)}
                  </select>
                  )
                : <span className="mono">{r.readsFrom || production[0] || ''}</span>}
            {p.canEdit ? <button type="button" className="btn btn-sm" onClick={() => p.onChange(p.rows.filter((_, j) => j !== i))} data-testid="channels-remove">Remove</button> : <span />}
          </div>
        ))}
      </div>
      {leaving && (
        <div className="banner warn" role="status" data-testid="channels-leaving">
          <span className="mark">!</span><span>{leaving}</span>
          {p.canEdit && <button type="button" className="btn btn-sm" disabled={p.busy} onClick={p.onConfirm} data-testid="channels-confirm-leaving">Save the list anyway</button>}
        </div>
      )}
      {p.canEdit && (
        <div className="row" style={{ gap: 8, marginTop: 10, flexWrap: 'wrap' }}>
          <button type="button" className="btn" onClick={() => p.onChange([...p.rows, { name: '', production: false, readsFrom: '' }])} data-testid="channels-add">Add a channel</button>
          <button type="button" className="btn btn-primary" disabled={!p.dirty || problem !== null || p.busy} onClick={p.onSave} data-testid="channels-save">{p.busy ? 'Saving...' : 'Save the list'}</button>
          {p.dirty && <button type="button" className="btn" onClick={p.onReset} data-testid="channels-reset">Undo the changes</button>}
          {p.dirty && problem && <span className="hint" data-testid="channels-why">{problem}</span>}
          {p.saved && !p.dirty && <span className="hint" data-testid="channels-saved">Saved. Each Gateway and Runner gets the list with its configuration folder.</span>}
        </div>
      )}
      {!p.canEdit && <div className="hint" data-testid="channels-read-only">An administrator changes the list.</div>}
      {!leaving && <ErrorBanner error={p.failure} />}
    </div>
  )
}

/** The Channels page of the console's settings: the install's channels list and its editor. */
export function ChannelsPage() {
  const client = useQueryClient()
  const isAdmin = useIsAdmin()
  const list = useReleaseChannels()
  const [rows, setRows] = useState<ChannelRow[] | null>(null)
  const held = channelRows(list)
  const shown = rows ?? held
  const save = useMutation({
    mutationFn: (confirmLeaving: boolean) => channelsApi.set(channelsBody(shown), confirmLeaving),
    onSuccess: (answer) => { client.setQueryData(releaseChannelsKey, answer); setRows(null) },
  })
  return (
    <ConsoleShell crumbs={[{ label: 'Channels', heading: true }]}>
      <div className="pane" data-testid="channels-page">
        <div className="page-head">
          <h1 className="page-title">Channels</h1>
          <span className="page-note">
            The release channels of the install. A channel marked production gets every rule that keeps work away from production: the preflight before it serves, the confirmation before another channel uses its
            connections, the warning on its recordings. Each other channel reads the read slots it leaves unbound from the production channel it names.
          </span>
        </div>
        <ChannelsView
          list={list} rows={shown} canEdit={isAdmin} busy={save.isPending} dirty={rows !== null && JSON.stringify(rows) !== JSON.stringify(held)} saved={save.isSuccess}
          failure={save.error} onChange={(next) => { save.reset(); setRows(next) }} onSave={() => save.mutate(false)} onConfirm={() => save.mutate(true)} onReset={() => setRows(null)}
        />
      </div>
    </ConsoleShell>
  )
}
