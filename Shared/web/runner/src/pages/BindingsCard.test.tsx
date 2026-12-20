import { isValidElement, type ReactElement, type ReactNode } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { ApiError } from '@dbdatakit/shell'
import { slotRows, storeLoginOf } from '../bindings'
import { BindingsCardView, type BindingsCardViewProps } from './BindingsCard'
import { PublishingSettingsView, channelsOf, type PublishingSettingsViewProps } from './PublishingSettings'

const rows = slotRows({
  slots: [{ channel: 'prod', slot: 'source', kind: 'sqlserver', tasks: ['load'], versions: [1] }, { channel: 'prod', slot: 'target', kind: 'postgres', tasks: ['load'], versions: [2] }],
  bindings: [{ channel: 'prod', slot: 'source', bound_to: 'erp', revision: 2 }],
}, 'prod')

function props(over: Partial<BindingsCardViewProps> = {}): BindingsCardViewProps {
  return { channel: 'prod', rows, canEdit: true, edits: {}, known: ['erp', 'warehouse'], busy: false, saved: null, failure: null, onEdit: () => {}, onSave: () => {}, ...over }
}
const html = (over?: Partial<BindingsCardViewProps>) => renderToStaticMarkup(BindingsCardView(props(over)))

function find(node: ReactNode, testId: string): ReactElement<Record<string, unknown>> | undefined {
  if (Array.isArray(node)) { for (const child of node) { const found = find(child, testId); if (found) return found } return undefined }
  if (!isValidElement(node)) return undefined
  const element = node as ReactElement<Record<string, unknown>>
  if (element.props['data-testid'] === testId) return element
  if (typeof element.type === 'function') return find((element.type as (p: unknown) => ReactNode)(element.props), testId)
  return find(element.props.children as ReactNode, testId)
}

describe('the connections of a channel', () => {
  it('lists each slot with its kind, its tasks and what it is bound to, and names the unbound one', () => {
    const text = html()
    expect(text.match(/runner-binding-row/g)).toHaveLength(2)
    expect(text).toContain('data-slot="source" data-bound="erp"')
    expect(text).toContain('sqlserver')
    expect(text).toContain('Not bound yet: target')
    expect(text).toContain('value="warehouse"')   // the known connections are offered
  })
  it('says a channel with no slot declares none', () => {
    const text = html({ rows: [] })
    expect(text).toContain('runner-bindings-empty')
    expect(text).not.toContain('runner-bindings-save')
  })
  it('shows a viewer the bindings without inputs and says why Save is off', () => {
    const text = html({ canEdit: false })
    expect(text).not.toContain('runner-binding-input')
    expect(text).toContain('runner-binding-value')
    expect(text).toContain('needs the admin role')
    expect(find(BindingsCardView(props({ canEdit: false })), 'runner-bindings-save')!.props.disabled).toBe(true)
  })
  it('disables Save until something changed and says so, then enables it', () => {
    expect(find(BindingsCardView(props()), 'runner-bindings-save')!.props.disabled).toBe(true)
    expect(html()).toContain('Change a connection first.')
    expect(find(BindingsCardView(props({ edits: { target: 'warehouse' } })), 'runner-bindings-save')!.props.disabled).toBe(false)
  })
  it('says why a typed value cannot be saved and disables Save while saving', () => {
    expect(html({ edits: { target: 'a b' } })).toContain('without spaces')
    expect(find(BindingsCardView(props({ edits: { target: 'w' }, busy: true })), 'runner-bindings-save')!.props.disabled).toBe(true)
  })
  it('hands the typed slot to the editor and presses Save', () => {
    const typed: string[] = []
    let saved = 0
    const view = BindingsCardView(props({ onEdit: (s, v) => typed.push(`${s}=${v}`), onSave: () => { saved++ }, edits: { target: 'w' } }))
    ;(find(view, 'runner-binding-input')!.props.onChange as (e: { target: { value: string } }) => void)({ target: { value: 'erp2' } })
    ;(find(view, 'runner-bindings-save')!.props.onClick as () => void)()
    expect(typed).toEqual(['source=erp2']); expect(saved).toBe(1)
  })
  it('offers to try a bound slot (not an unbound one, not a viewer) and shows how far the runner got, in its words (UI08)', () => {
    const tried: string[] = []
    const answer = { slot: 'source', bound_to: 'erp', ok: false, step: 'login' as const, message: "The connection 'erp' bound to the slot 'source' needs env:ERP_PASSWORD, which nothing answers.", connected: false }
    const view = BindingsCardView(props({ onTry: (s) => tried.push(s), tested: { source: answer } }))
    const text = renderToStaticMarkup(view)
    expect(text.match(/runner-binding-try/g)).toHaveLength(1)   // source is bound, target is not
    expect(text).toContain('data-step="login"')
    expect(text).toContain('needs env:ERP_PASSWORD')
    ;(find(view, 'runner-binding-try')!.props.onClick as () => void)()
    expect(tried).toEqual(['source'])
    expect(html({ onTry: () => {}, canEdit: false })).not.toContain('runner-binding-try')
    expect(html({ onTry: () => {}, edits: { source: 'other' } })).not.toContain('runner-binding-try')   // a typed change is tried after it is saved
    expect(find(BindingsCardView(props({ onTry: () => {}, trying: 'source' })), 'runner-binding-try')!.props.disabled).toBe(true)
  })
  it('shows what was saved and the runner\'s refusal', () => {
    expect(html({ saved: ['target'] })).toContain('Bound in prod: target.')
    expect(html({ failure: new ApiError(403, 'This needs the publisher role, and for an existing package it must be one this client created, or the admin role.', null) })).toContain('must be one this client created')
  })
})

describe('the require-signatures setting', () => {
  const settings = (over: Partial<PublishingSettingsViewProps> = {}): PublishingSettingsViewProps => ({ requireSignatures: false, loading: false, error: null, canEdit: true, onToggle: () => {}, ...over })
  it('shows the value, says what it does, and offers the switch to an administrator', () => {
    const text = renderToStaticMarkup(PublishingSettingsView(settings()))
    expect(text).toContain('data-value="false"')
    expect(text).toContain('Turn on')
    expect(renderToStaticMarkup(PublishingSettingsView(settings({ requireSignatures: true })))).toContain('every new publish is refused')
    expect(find(PublishingSettingsView(settings()), 'runner-require-signatures-toggle')!.props.disabled).toBe(false)
  })
  it('disables the switch for anyone else and says why; shows loading and the runner\'s refusal', () => {
    const view = PublishingSettingsView(settings({ canEdit: false }))
    expect(find(view, 'runner-require-signatures-toggle')!.props.disabled).toBe(true)
    expect(renderToStaticMarkup(view)).toContain('needs the admin role')
    expect(renderToStaticMarkup(PublishingSettingsView(settings({ requireSignatures: null, loading: true })))).toContain('runner-settings-loading')
    expect(renderToStaticMarkup(PublishingSettingsView(settings({ requireSignatures: null, error: new ApiError(503, 'The runner did not answer', null) })))).toContain('The runner did not answer')
  })
})

describe('the trial-run requirement and the channels', () => {
  const settings = (over: Partial<PublishingSettingsViewProps> = {}): PublishingSettingsViewProps =>
    ({ requireSignatures: false, requireTrialRun: false, channels: ['prod', 'dev'], channelsDraft: 'prod, dev', loading: false, error: null, canEdit: true, onToggle: () => {}, ...over })
  it('shows each with what it does, and offers the controls to an administrator', () => {
    const text = renderToStaticMarkup(PublishingSettingsView(settings()))
    expect(text).toContain('Require a trial run before prod')
    expect(text).toContain('Now: prod, dev.')
    expect(text).toContain('applies at its next start')
    expect(find(PublishingSettingsView(settings()), 'runner-require-trial-run-toggle')!.props.disabled).toBe(false)
    // nothing changed yet: Save waits
    expect(find(PublishingSettingsView(settings()), 'runner-channels-save')!.props.disabled).toBe(true)
    expect(find(PublishingSettingsView(settings({ channelsDraft: 'prod test dev' })), 'runner-channels-save')!.props.disabled).toBe(false)
    expect(find(PublishingSettingsView(settings({ channelsDraft: ' , ' })), 'runner-channels-save')!.props.disabled).toBe(true)
  })
  it('presses the buttons, disables them for anyone else, and shows the runner\'s refusal', () => {
    let toggled = 0, saved = 0
    const view = PublishingSettingsView(settings({ channelsDraft: 'prod, test', onToggleTrialRun: () => { toggled++ }, onSaveChannels: () => { saved++ } }))
    find(view, 'runner-require-trial-run-toggle')!.props.onClick()
    find(view, 'runner-channels-save')!.props.onClick()
    expect([toggled, saved]).toEqual([1, 1])
    const other = PublishingSettingsView(settings({ canEdit: false, channelsDraft: 'prod, test' }))
    expect(find(other, 'runner-require-trial-run-toggle')!.props.disabled).toBe(true)
    expect(find(other, 'runner-channels-save')!.props.disabled).toBe(true)
    expect(find(other, 'runner-channels-input')!.props.disabled).toBe(true)
    expect(renderToStaticMarkup(PublishingSettingsView(settings({ channelsError: new ApiError(400, "'Test' is not a channel name", null) })))).toContain('is not a channel name')
  })
  it('reads the channels as typed, at commas or spaces', () => {
    expect(channelsOf('prod, test  dev,')).toEqual(['prod', 'test', 'dev'])
    expect(channelsOf('')).toEqual([])
  })
})

// plan 28c E20d: the run login of a bound connection is set on the runner's own screen, into its store, and never shown
describe('the login of a bound slot', () => {
  const connections = [
    { name: 'erp', secret_ref: 'secret:dbdatakit:sync:connection:erp:read', run_secret_ref: 'secret:dbdatakit:sync:connection:erp:run' },
    { name: 'warehouse', secret_ref: 'env:WAREHOUSE_PASSWORD' },
  ]
  it('names the run login of the store, and nothing for a login outside it or an unknown connection', () => {
    expect(storeLoginOf(connections, 'erp')).toBe('dbdatakit:sync:connection:erp:run')
    expect(storeLoginOf([{ name: 'erp', secret_ref: 'secret:dbdatakit:sync:connection:erp' }], 'erp')).toBe('dbdatakit:sync:connection:erp')
    expect(storeLoginOf(connections, 'warehouse')).toBeNull()
    expect(storeLoginOf(connections, 'other')).toBeNull()
    expect(storeLoginOf(connections, null)).toBeNull()
  })
  it('offers a write-only field on the bound slot, for an administrator only', () => {
    const over = { loginOf: (slot: string) => (slot === 'source' ? 'dbdatakit:sync:connection:erp:run' : null), onSetLogin: () => {}, loginSet: { source: { ok: true, message: 'Stored as dbdatakit:sync:connection:erp:run.' } } }
    const text = html(over)
    expect(text.match(/data-testid="runner-binding-login"/g)).toHaveLength(1)
    expect(text).toContain('data-secret="dbdatakit:sync:connection:erp:run"')
    expect(text).toContain('type="password"')
    expect(text).toContain('Stored as dbdatakit:sync:connection:erp:run.')
    expect(html({ ...over, canEdit: false })).not.toContain('runner-binding-login')
  })
})
