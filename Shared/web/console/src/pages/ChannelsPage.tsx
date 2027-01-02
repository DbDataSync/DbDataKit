import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Fragment, useState } from 'react'
import { CHANNEL_KINDS, channelsApi, ErrorBanner, releaseChannelsKey, useIsAdmin, useReleaseChannels, type ReleaseChannels } from '@dbdatakit/shell'
import { ConsoleShell } from '../ConsoleShell'
import { channelOrphansApi, channelOrphansKey, channelRows, channelsBody, channelsProblem, leavingWarning, removeChannel, renameChannel, renameProblem, orphanChannel, orphanDoneText, orphanLabel, orphanProductionWarning, preflightRefusal, evaluationWarning, productionNames, type ChannelOrphan, type ChannelOrphans, type ChannelRow } from '../channels'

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
 * The install's lifecycle as the administrator edits it: each channel, its kind (development, test or production) and the channels whose data it may read. Saving writes
 * `lifecycles/default.yaml` in the console's configuration repository in the person's name and sends it to every Gateway and Runner with its configuration folder. Hook-free
 * so a test can draw it.
 * Design: docs/publishing.md#the-lifecycle
 */
export function ChannelsView(p: ChannelsViewProps) {
  const problem = channelsProblem(p.rows) ?? renameProblem(p.list, p.rows)
  const leaving = leavingWarning(p.failure)
  const set = (i: number, change: Partial<ChannelRow>) => p.onChange(p.rows.map((r, j) => (j === i ? { ...r, ...change } : r)))
  const toggleRead = (i: number, other: string, on: boolean) =>
    set(i, { mayRead: on ? [...p.rows[i].mayRead, other] : p.rows[i].mayRead.filter((m) => m !== other) })
  const grid = { gridTemplateColumns: '2fr 1.2fr 2.6fr 0.8fr', gap: 14 } as const
  return (
    <div data-testid="channels-view">
      {p.list?.problem && <div className="banner error" role="alert" data-testid="channels-file-problem"><span className="mark">!</span><span>{p.list.problem} Until it is put right, the console refuses each action that needs the channels, and each Gateway and Runner keeps the channels it last received. The rows below are a new install's channels; saving them writes lifecycles/default.yaml.</span></div>}
      <div className="card flush" role="table" aria-label="Channels" data-testid="channels-rows">
        <div className="grid-head" role="row" style={grid}><span>Channel</span><span>Kind</span><span>May read</span><span /></div>
        {p.rows.map((r, i) => {
          const others = p.rows.filter((o, j) => j !== i && o.name.trim() !== '').map((o) => o.name.trim())
          return (
            <div key={i} role="row" className="grid-row" style={grid} data-testid="channels-row" data-channel={r.name} data-kind={r.kind}>
              {p.canEdit && !r.held
                ? <input className="input mono" aria-label="Channel name" value={r.name} onChange={(e) => p.onChange(renameChannel(p.rows, i, e.target.value))} data-testid="channels-name" />
                : <span className="mono" title={p.canEdit ? "A channel can't be renamed." : undefined} data-testid="channels-name-fixed">{r.name}</span>}
              {p.canEdit
                ? (
                  <select className="input" aria-label="Kind" value={r.kind} onChange={(e) => set(i, { kind: e.target.value as ChannelRow['kind'] })} data-testid="channels-kind">
                    {CHANNEL_KINDS.map((k) => <option key={k} value={k}>{k}</option>)}
                  </select>
                  )
                : <span>{r.kind}</span>}
              <span className="row" style={{ gap: 10, flexWrap: 'wrap' }} data-testid="channels-may-read">
                {p.canEdit
                  ? others.map((o) => (
                    <label key={o} className="row" style={{ gap: 4 }}>
                      <input type="checkbox" checked={r.mayRead.includes(o)} onChange={(e) => toggleRead(i, o, e.target.checked)} data-testid="channels-may-read-channel" data-other={o} /> <span className="mono">{o}</span>
                    </label>
                  ))
                  : <span className="mono">{r.mayRead.join(', ')}</span>}
                {p.canEdit && others.length === 0 && <span className="hint">no other channel</span>}
              </span>
              {p.canEdit ? <button type="button" className="btn btn-sm" onClick={() => p.onChange(removeChannel(p.rows, i))} data-testid="channels-remove">Remove</button> : <span />}
            </div>
          )
        })}
      </div>
      {leaving && (
        <div className="banner warn" role="status" data-testid="channels-leaving">
          <span className="mark">!</span><span>{leaving}</span>
          {p.canEdit && <button type="button" className="btn btn-sm" disabled={p.busy} onClick={p.onConfirm} data-testid="channels-confirm-leaving">Save the list anyway</button>}
        </div>
      )}
      {p.canEdit && (
        <div className="row" style={{ gap: 8, marginTop: 10, flexWrap: 'wrap' }}>
          <button type="button" className="btn" onClick={() => p.onChange([...p.rows, { name: '', kind: 'development', mayRead: [] }])} data-testid="channels-add">Add a channel</button>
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

export interface OrphansViewProps {
  orphans: ChannelOrphans | undefined
  /** The channels of the list, which an item can move to. */
  channels: string[]
  /** The production channels of the list: a move into one shows its warning before the person presses Move. */
  production?: string[]
  busy: boolean
  done: string | null
  failure: unknown
  /** A move again with `confirmPreflight` activates a package whose preflight found errors; with `confirmEvaluation` it moves an agent whose evaluation is below the new channel's minimum. */
  onMove: (item: ChannelOrphan, to: string, confirmPreflight?: boolean, confirmEvaluation?: boolean) => void
  onRemove: (item: ChannelOrphan) => void
  /** The item and channel of the last move and what it confirmed, so a preflight refusal or an evaluation warning can be confirmed. */
  lastMove?: { item: ChannelOrphan; to: string; confirmEvaluation?: boolean } | null
}

/**
 * What is left under a channel the list does not hold (taking a channel off the list moves nothing): each item with its server and channel, which the administrator moves
 * to a channel of the list or removes, and each server that did not answer. Hook-free so a test can draw it.
 * Design: docs/publishing.md#what-is-left-under-a-channel-off-the-list
 */
export function OrphansView(p: OrphansViewProps) {
  const [to, setTo] = useState<Record<number, string>>({})
  if (!p.orphans) return null
  const refusal = preflightRefusal(p.failure)
  const evaluation = evaluationWarning(p.failure)
  const grid = { gridTemplateColumns: '1.2fr 1fr 2.4fr 1.6fr 2.2fr', gap: 14 } as const
  return (
    <div data-testid="channels-orphans" style={{ marginTop: 18 }}>
      <h2 className="section-title">Left under channels off the list</h2>
      {p.orphans.items.length === 0 && p.orphans.not_read.length === 0 && <div className="hint" data-testid="channels-orphans-none">Nothing is left under a channel the list does not hold.</div>}
      {p.orphans.items.length > 0 && (
        <div className="card flush" role="table" aria-label="Left under channels off the list">
          <div className="grid-head" role="row" style={grid}><span>Server</span><span>Lifecycle / channel</span><span>What</span><span>Holds</span><span /></div>
          {p.orphans.items.map((item, i) => {
            const target = to[i] ?? p.channels[0] ?? ''
            const warning = target === '' ? null : orphanProductionWarning(item, target, p.production ?? [])
            return (
              <Fragment key={i}>
              <div role="row" className="grid-row" style={grid} data-testid="channels-orphan" data-what={item.what} data-server={item.server_name}>
                <span>{item.server_name}</span>
                <span className="mono">{orphanChannel(item)}</span>
                <span>{orphanLabel(item)}</span>
                <span className="hint">{item.detail}</span>
                <span className="row" style={{ gap: 6 }}>
                  <select className="input" aria-label="Move to" value={target} onChange={(e) => setTo({ ...to, [i]: e.target.value })} data-testid="channels-orphan-to">
                    {p.channels.map((c) => <option key={c} value={c}>{c}</option>)}
                  </select>
                  <button type="button" className="btn btn-sm" disabled={p.busy || target === ''} onClick={() => p.onMove(item, target)} data-testid="channels-orphan-move">Move</button>
                  <button type="button" className="btn btn-sm" disabled={p.busy} onClick={() => p.onRemove(item)} data-testid="channels-orphan-remove">Remove</button>
                </span>
              </div>
              {warning && <div className="banner warn" role="alert" data-testid="channels-orphan-production"><span className="mark">!</span><span>{warning}</span></div>}
              </Fragment>
            )
          })}
        </div>
      )}
      {p.orphans.not_read.map((n) => (
        <div key={n.server} className="banner warn" role="status" data-testid="channels-orphans-not-read"><span className="mark">!</span><span>{n.problem} What it holds is not listed.</span></div>
      ))}
      {p.done && <div className="hint" data-testid="channels-orphan-done">{p.done}</div>}
      {refusal && p.lastMove ? (
        <div className="banner warn" role="alert" data-testid="channels-orphan-preflight">
          <span className="mark">!</span>
          <span>{refusal}</span>
          <button type="button" className="btn btn-sm" disabled={p.busy} onClick={() => p.onMove(p.lastMove!.item, p.lastMove!.to, true, p.lastMove!.confirmEvaluation)} data-testid="channels-orphan-confirm-preflight">Activate anyway</button>
        </div>
      ) : evaluation && p.lastMove ? (
        <div className="banner warn" role="alert" data-testid="channels-orphan-evaluation">
          <span className="mark">!</span>
          <span>{evaluation}</span>
          <button type="button" className="btn btn-sm" disabled={p.busy} onClick={() => p.onMove(p.lastMove!.item, p.lastMove!.to, false, true)} data-testid="channels-orphan-confirm-evaluation">Move anyway</button>
        </div>
      ) : <ErrorBanner error={p.failure} />}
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
    onSuccess: (answer) => { client.setQueryData(releaseChannelsKey, answer); setRows(null); void client.invalidateQueries({ queryKey: channelOrphansKey }) },
  })
  const orphans = useQuery({ queryKey: channelOrphansKey, queryFn: channelOrphansApi.list, enabled: isAdmin })
  const act = useMutation({
    mutationFn: (a: { item: ChannelOrphan; to?: string; confirmPreflight?: boolean; confirmEvaluation?: boolean }) =>
      (a.to ? channelOrphansApi.move(a.item, a.to, a.confirmPreflight, a.confirmEvaluation) : channelOrphansApi.remove(a.item)),
    onSettled: () => { void client.invalidateQueries({ queryKey: channelOrphansKey }) },
  })
  const lastMove = act.variables?.to ? { item: act.variables.item, to: act.variables.to, confirmEvaluation: act.variables.confirmEvaluation } : null
  return (
    <ConsoleShell crumbs={[{ label: 'Channels', heading: true }]}>
      <div className="pane" data-testid="channels-page">
        <div className="page-head">
          <h1 className="page-title">Channels</h1>
          <span className="page-note">
            The channels of the install's lifecycle. A channel of kind production gets every rule that keeps work away from production: the preflight before it serves, the confirmation before another channel
            uses its connections, the warning on its recordings. May read lists the channels whose data a channel may read; it refuses nothing. Until deployments fill every connection, a read slot a channel
            leaves unbound uses the binding of the first production channel it may read.
          </span>
        </div>
        <ChannelsView
          list={list} rows={shown} canEdit={isAdmin} busy={save.isPending} dirty={rows !== null && JSON.stringify(rows) !== JSON.stringify(held)} saved={save.isSuccess}
          failure={save.error} onChange={(next) => { save.reset(); setRows(next) }} onSave={() => save.mutate(false)} onConfirm={() => save.mutate(true)} onReset={() => setRows(null)}
        />
        {isAdmin && (
          <OrphansView
            orphans={orphans.data} channels={held.map((r) => r.name)} production={productionNames(held)} busy={act.isPending} done={act.data ? orphanDoneText(act.data) : null} failure={act.error ?? orphans.error}
            onMove={(item, to, confirmPreflight, confirmEvaluation) => act.mutate({ item, to, confirmPreflight, confirmEvaluation })} onRemove={(item) => act.mutate({ item })} lastMove={lastMove}
          />
        )}
      </div>
    </ConsoleShell>
  )
}
