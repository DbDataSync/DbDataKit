import { useState } from 'react'
import { DEV, isProduction, type ReleaseChannels } from '@dbdatakit/shell'
import type { DeployTarget } from '../deploys'
import { BUILD_STATUS } from '../model'

/** What "Preview with data" asks the console for: the Gateway, the instance the preview is of, and the preview's own name and channel when the person gives them (the console's defaults otherwise). */
export interface PreviewRequest { target: string; previews: string; name?: string; channel?: string }

/** The Gateways a preview can go to: those the console manages that take an app (every Gateway, when the kind's routes are read). */
export function previewTargets(targets: readonly DeployTarget[]): DeployTarget[] {
  return targets.filter((t) => t.product === 'gateway' && t.accepts)
}

/**
 * Why "Preview with data" cannot be pressed yet, in words, or null when it can: the person writes in the workspace, and chooses a Gateway the console manages and the instance of it the preview is of; a channel they give is
 * not production.
 */
export function previewDataButton({ canWrite, status, target, targets, instance, channel = '', busy, channels }: { canWrite: boolean; status: string; target: string; targets: readonly DeployTarget[]; instance: string; channel?: string; busy: boolean; channels?: ReleaseChannels }): { enabled: boolean; why: string | null } {
  if (!canWrite) return { enabled: false, why: 'Sending a preview needs the author role in this project.' }
  if (status !== BUILD_STATUS.succeeded) return { enabled: false, why: 'Only a build that succeeded is sent.' }
  if (busy) return { enabled: false, why: 'Sending the preview...' }
  const offered = previewTargets(targets)
  if (target === '') return { enabled: false, why: offered.length === 0 ? 'The console manages no Gateway to send a preview to: an administrator adds one under Servers.' : 'Choose the Gateway the preview goes to.' }
  const known = offered.find((t) => t.id === target)
  if (!known) return { enabled: false, why: 'Choose a Gateway the console manages.' }
  if (!known.reachable) return { enabled: false, why: `${known.name} is not answering the console.` }
  if (instance.trim() === '') return { enabled: false, why: 'Name the instance on that Gateway the preview is of: the people who may open it may open its preview.' }
  if (isProduction(channels, channel.trim())) return { enabled: false, why: `A preview goes to a channel that is not production; ${channel.trim()} is a production channel.` }
  return { enabled: true, why: null }
}

/**
 * "Preview with data": the console publishes the build, as the signed-in person, to a channel of a Gateway other than production and saves a preview instance that runs exactly that version and names the instance it previews.
 * The person opens it at the Gateway at its own address, signed in as themselves: it reads the data of the instance it previews and shows the semantic figures they may see, and it keeps no change unless its setting
 * `preview.writes` is on. It sends nothing itself: `onSend` gets what the person chose.
 */
export function PreviewDataForm({ canWrite, status, targets = [], busy, onSend, initialTarget = '', initialInstance = '', channels }: {
  canWrite: boolean; status: string; targets?: readonly DeployTarget[]; busy: boolean
  /** The install's channels list, which says which channels are production; undefined until it arrives. */
  channels?: ReleaseChannels
  onSend: (request: PreviewRequest) => void; initialTarget?: string; initialInstance?: string
}) {
  const [chosen, setTarget] = useState(initialTarget)
  const [instance, setInstance] = useState(initialInstance)
  const [name, setName] = useState('')
  const [channel, setChannel] = useState('')
  const offered = previewTargets(targets)
  // the only Gateway is chosen without asking
  const target = chosen !== '' ? chosen : offered.length === 1 ? offered[0]!.id : ''
  const state = previewDataButton({ canWrite, status, target, targets, instance, channel, busy, channels })
  const send = () => onSend({ target, previews: instance.trim(), ...(name.trim() ? { name: name.trim() } : {}), ...(channel.trim() ? { channel: channel.trim() } : {}) })
  return (
    <form className="row" style={{ gap: 8, alignItems: 'center', flexWrap: 'wrap', marginTop: 10 }} data-testid="wsp-preview-data-form" onSubmit={(e) => { e.preventDefault(); if (state.enabled) send() }}>
      <select className="input" aria-label="Preview on" value={target} onChange={(e) => setTarget(e.target.value)} data-testid="wsp-preview-data-target">
        <option value="">{offered.length === 0 ? 'No Gateway to preview on' : 'Choose a Gateway'}</option>
        {offered.map((t) => <option key={t.id} value={t.id}>{t.name}{t.reachable ? '' : ' (not answering)'}</option>)}
      </select>
      <input className="input mono" style={{ width: 170 }} aria-label="Previews the instance" placeholder="previews the instance" value={instance} onChange={(e) => setInstance(e.target.value)} data-testid="wsp-preview-data-instance" />
      <input className="input mono" style={{ width: 190 }} aria-label="Name of the preview" placeholder="name (app and draft)" value={name} onChange={(e) => setName(e.target.value)} data-testid="wsp-preview-data-name" />
      <input className="input mono" style={{ width: 110 }} aria-label="Channel" placeholder={`channel (${DEV})`} value={channel} onChange={(e) => setChannel(e.target.value)} data-testid="wsp-preview-data-channel" />
      <button type="submit" className="btn" disabled={!state.enabled} title={state.why ?? undefined} data-testid="wsp-preview-data">Preview with data</button>
      <span className="hint" data-testid="wsp-preview-data-why">{state.why ?? 'The console sends this build to the Gateway as a preview instance of its own, as you: it reads the data of the instance it previews and changes nothing.'}</span>
    </form>
  )
}
