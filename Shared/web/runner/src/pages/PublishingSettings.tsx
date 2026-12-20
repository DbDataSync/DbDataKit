import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ErrorBanner, TrustStore } from '@dbdatakit/shell'
import { runnerApi } from '../api'
import { signaturesText } from '../bindings'
import { ConfirmDialog } from './Dialogs'
import { TaskLimits } from './TaskLimits'

/** What the trial-run requirement does, in the words the card and its confirmation use. */
export function trialRunText(on: boolean): string {
  return on
    ? 'On: a version reaches prod only after a run of it succeeded in another channel, with that channel\'s own connections. A dry run does not count.'
    : 'Off: a version may be promoted to prod without a trial run.'
}

/** The channels typed in the field, as the runner takes them: names split at commas or spaces, empty ones left out. */
export function channelsOf(text: string): string[] {
  return text.split(/[\s,]+/).map(c => c.trim()).filter(c => c.length > 0)
}

export interface PublishingSettingsViewProps {
  /** Null while the setting is not known. */
  requireSignatures: boolean | null
  /** Null while the setting is not known. */
  requireTrialRun?: boolean | null
  /** The channels the group serves; null while they are not known. */
  channels?: string[] | null
  /** The channels field as typed. */
  channelsDraft?: string
  loading: boolean
  error: unknown
  /** The runner's refusal of the channels last saved. */
  channelsError?: unknown
  channelsSaving?: boolean
  canEdit: boolean
  onToggle: () => void
  onToggleTrialRun?: () => void
  onChannelsDraft?: (text: string) => void
  onSaveChannels?: () => void
}

/**
 * The group's publishing settings without their calls (its `runner.yaml`): whether a version needs a valid signature, whether it needs a trial run
 * before prod, and the channels the group serves, each with its control for an administrator. Hook-free so a test can draw it and press its buttons.
 */
export function PublishingSettingsView(p: PublishingSettingsViewProps) {
  const why = !p.canEdit && <span className="hint">Changing it needs the admin role on this server.</span>
  const draft = p.channelsDraft ?? ''
  const unchanged = p.channels != null && channelsOf(draft).join(',') === p.channels.join(',')
  return (
    <div className="card" data-testid="runner-settings">
      <div className="card-body">
        <div className="card-title">Publishing</div>
        <ErrorBanner error={p.error} />
        {p.loading && <div className="empty" data-testid="runner-settings-loading">Loading...</div>}
        {p.requireSignatures !== null && (
          <>
            <div data-testid="runner-require-signatures" data-value={p.requireSignatures}>Require signatures: <strong>{p.requireSignatures ? 'on' : 'off'}</strong></div>
            <div className="hint" data-testid="runner-require-signatures-text">{signaturesText(p.requireSignatures)}</div>
            <div className="row" style={{ gap: 12, marginTop: 8 }}>
              <button type="button" className="btn" disabled={!p.canEdit} onClick={p.onToggle} data-testid="runner-require-signatures-toggle">{p.requireSignatures ? 'Turn off' : 'Turn on'}</button>
              {!p.canEdit && <span className="hint" data-testid="runner-require-signatures-why">Changing it needs the admin role on this server.</span>}
            </div>
          </>
        )}
        {p.requireTrialRun != null && (
          <div style={{ marginTop: 16 }}>
            <div data-testid="runner-require-trial-run" data-value={p.requireTrialRun}>Require a trial run before prod: <strong>{p.requireTrialRun ? 'on' : 'off'}</strong></div>
            <div className="hint" data-testid="runner-require-trial-run-text">{trialRunText(p.requireTrialRun)}</div>
            <div className="row" style={{ gap: 12, marginTop: 8 }}>
              <button type="button" className="btn" disabled={!p.canEdit} onClick={p.onToggleTrialRun} data-testid="runner-require-trial-run-toggle">{p.requireTrialRun ? 'Turn off' : 'Turn on'}</button>
              {why}
            </div>
          </div>
        )}
        {p.channels != null && (
          <div style={{ marginTop: 16 }}>
            <label htmlFor="runner-channels-input">Channels the group serves</label>
            <div className="row" style={{ gap: 12, marginTop: 4 }}>
              <input id="runner-channels-input" className="input" value={draft} disabled={!p.canEdit || p.channelsSaving} onChange={e => p.onChannelsDraft?.(e.target.value)} data-testid="runner-channels-input" />
              <button type="button" className="btn" disabled={!p.canEdit || p.channelsSaving || unchanged || channelsOf(draft).length === 0} onClick={p.onSaveChannels} data-testid="runner-channels-save">Save</button>
              {why}
            </div>
            <div className="hint" data-testid="runner-channels-text">
              Now: {p.channels.join(', ')}. Each runner of the group reads the channels when it starts, so a change applies at its next start.
            </div>
            <ErrorBanner error={p.channelsError} />
          </div>
        )}
      </div>
    </div>
  )
}

/** The publishing settings of the runner's group: who may change them is the runner's rule (an administrator), and each change is written into its `runner.yaml` and audited there. */
export function PublishingSettings({ canEdit }: { canEdit: boolean }) {
  const client = useQueryClient()
  const settings = useQuery({ queryKey: ['runner', 'settings'], queryFn: runnerApi.settings, refetchInterval: 10000 })
  const [asking, setAsking] = useState<'signatures' | 'trial' | null>(null)
  const [draft, setDraft] = useState<string | null>(null)
  const saveChannels = useMutation({
    mutationFn: (channels: string[]) => runnerApi.setChannels(channels),
    onSuccess: () => { setDraft(null); void client.invalidateQueries({ queryKey: ['runner'] }) },
  })
  const on = settings.data?.require_signatures ?? null
  const trial = settings.data?.require_trial_run ?? null
  const channels = settings.data?.channels ?? null
  return (
    <>
      <PublishingSettingsView
        requireSignatures={on} requireTrialRun={trial} channels={channels} channelsDraft={draft ?? channels?.join(', ') ?? ''}
        loading={settings.isLoading} error={settings.error} channelsError={saveChannels.error} channelsSaving={saveChannels.isPending} canEdit={canEdit}
        onToggle={() => setAsking('signatures')} onToggleTrialRun={() => setAsking('trial')}
        onChannelsDraft={setDraft} onSaveChannels={() => saveChannels.mutate(channelsOf(draft ?? ''))}
      />
      {asking === 'signatures' && on !== null && (
        <ConfirmDialog
          label={on ? 'Turn off' : 'Turn on'}
          text={on ? 'Versions are accepted unsigned again and recorded as unsigned.' : signaturesText(true)}
          go={() => runnerApi.setRequireSignatures(!on)}
          onCancel={() => setAsking(null)}
          onDone={() => { setAsking(null); void client.invalidateQueries({ queryKey: ['runner'] }) }}
        />
      )}
      {asking === 'trial' && trial !== null && (
        <ConfirmDialog
          label={trial ? 'Turn off' : 'Turn on'}
          text={trialRunText(!trial)}
          go={() => runnerApi.setRequireTrialRun(!trial)}
          onCancel={() => setAsking(null)}
          onDone={() => { setAsking(null); void client.invalidateQueries({ queryKey: ['runner'] }) }}
        />
      )}
      <div className="card" style={{ marginTop: 12 }}><div className="card-body"><TaskLimits canEdit={canEdit} /></div></div>
      <div style={{ marginTop: 12 }}><TrustStore kind="integration" api={runnerApi.trust} canEdit={canEdit} /></div>
    </>
  )
}
