import { isValidElement, type ReactElement, type ReactNode } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it, vi } from 'vitest'
import { ApiError } from '@dbdatakit/shell'
import { gatewayApi } from '../api'
import { addOutboundEntry, outboundOffer, BLOCKED_NOTE, GRANTED_BY_DEFINITION, GRANTED_BY_FILE, GrantsView, HandOverView, ownerLabel, POLICY_BY_DEFINITION, POLICY_BY_FILE, PolicyView, type HandOverViewProps } from './DataSourcesPage'

function props(over: Partial<HandOverViewProps> = {}): HandOverViewProps {
  return { owners: ['workspace-0a1b2c'], name: 'erp', managedBy: null, chosen: '', busy: false, done: null, failure: null, onChoose: () => {}, onAdopt: () => {}, ...over }
}

const html = (over?: Partial<HandOverViewProps>) => renderToStaticMarkup(HandOverView(props(over)))

function find(node: ReactNode, testId: string): ReactElement<Record<string, unknown>> | undefined {
  if (Array.isArray(node)) { for (const child of node) { const found = find(child, testId); if (found) return found } return undefined }
  if (!isValidElement(node)) return undefined
  const element = node as ReactElement<Record<string, unknown>>
  if (element.props['data-testid'] === testId) return element
  return find(element.props.children as ReactNode, testId)
}

describe('handing a data source to a client', () => {
  it('offers the client ids that own definitions here and waits for an id other than the owner before the button can be pressed', () => {
    expect(html()).toContain('<option value="workspace-0a1b2c">')
    expect(html()).toContain('list="hand-over-owners-erp"')
    const disabled = (over: Partial<HandOverViewProps>) => find(HandOverView(props(over)), 'hand-over-button')!.props.disabled
    expect(disabled({})).toBe(true)
    expect(disabled({ chosen: 'console-1' })).toBe(false)
    expect(disabled({ chosen: 'console-1', managedBy: 'console-1' })).toBe(true)
    expect(disabled({ chosen: 'console-1', busy: true })).toBe(true)
  })

  it('hands over the id typed when the button is pressed, whether or not it is one of the choices', () => {
    const onAdopt = vi.fn()
    ;(find(HandOverView(props({ chosen: 'console-1', onAdopt })), 'hand-over-button')!.props.onClick as () => void)()
    expect(onAdopt).toHaveBeenCalledTimes(1)
    const onChoose = vi.fn()
    ;(find(HandOverView(props({ onChoose })), 'hand-over-client')!.props.onChange as (e: { target: { value: string } }) => void)({ target: { value: ' console-1 ' } })
    expect(onChoose).toHaveBeenCalledWith('console-1')
  })

  it('says what came of it: handed over, already theirs, or the gateway\'s own refusal', () => {
    expect(html({ done: { name: 'erp', managed_by: 'console-1', adopted: true } })).toContain('Handed to console-1.')
    expect(html({ done: { name: 'erp', managed_by: 'console-1', adopted: false } })).toContain('Already theirs.')
    expect(html({ failure: new ApiError(409, 'The data source carries a serving policy (extensions.gateway).') })).toContain('serving policy')
    expect(html({ failure: new TypeError('failed to fetch') })).toContain('did not answer')
  })

  it('names the owner of a data source: by hand, or its client id', () => {
    expect(ownerLabel(null)).toBe('by hand')
    expect(ownerLabel('console-1')).toBe('console-1')
  })
})

describe('who may use a data source', () => {
  it('shows a published definition’s grants read-only, with the sentence that says where to change them', () => {
    const view = GrantsView({ grants: { groups: ['Finance', 'auditors'], everyone: false, source: 'definition' } })
    const markup = renderToStaticMarkup(view)
    expect(GRANTED_BY_DEFINITION).toBe('Granted by the published definition; change them in the project and publish again')
    expect(markup).toContain(GRANTED_BY_DEFINITION)
    expect(markup).toContain('Finance')
    expect(markup).toContain('auditors')
    expect(markup).not.toMatch(/<(input|button|textarea|select)/)           // nothing here changes them
  })

  it('says everyone, or that no group is granted, and that a hand-made file is the file’s own', () => {
    expect(renderToStaticMarkup(GrantsView({ grants: { groups: [], everyone: true, source: 'definition' } }))).toContain('Everyone who signs in')
    expect(renderToStaticMarkup(GrantsView({ grants: { groups: [], everyone: false, source: 'definition' } }))).toContain('No group is granted')
    const byHand = renderToStaticMarkup(GrantsView({ grants: { groups: ['ops'], everyone: false, source: 'file' } }))
    expect(byHand).toContain('ops')
    expect(byHand).toContain('made by hand')
    expect(byHand).not.toContain(GRANTED_BY_DEFINITION)
    expect(GRANTED_BY_FILE).toContain('made by hand')
  })

  it('shows nothing for a file that did not load', () => {
    expect(renderToStaticMarkup(GrantsView({ grants: null }))).toBe('')
    expect(renderToStaticMarkup(GrantsView({ grants: undefined }))).toBe('')
  })
})

describe('how a data source is served', () => {
  it('shows a published definition’s policy read-only and says a publish replaces it whole', () => {
    const view = PolicyView({ policy: { origin: 'definition', fields: { batch_size: '1000', classifier: 'strict' }, blocked: {} } })
    const text = renderToStaticMarkup(view)
    expect(text).toContain('data-testid="data-source-policy-batch_size"')
    expect(text).toContain('1000')
    expect(text).toContain(POLICY_BY_DEFINITION)
    expect(find(view, 'data-source-policy-origin')?.props['data-origin']).toBe('definition')
    // read-only: no input, no button
    expect(text).not.toContain('<input')
    expect(text).not.toContain('<button')
  })

  it('says a hand-made file’s policy is the file’s, and says when the policy is empty', () => {
    expect(renderToStaticMarkup(PolicyView({ policy: { origin: 'file', fields: { batch_size: '64' }, blocked: {} } }))).toContain(POLICY_BY_FILE)
    expect(renderToStaticMarkup(PolicyView({ policy: { origin: 'definition', fields: {}, blocked: {} } }))).toContain('No serving policy is set')
  })

  it('shows allow_writes and the trusted directories as the file’s, with the sentence that a published definition never carries them', () => {
    const text = renderToStaticMarkup(PolicyView({ policy: { origin: 'file', fields: {}, blocked: { allow_writes: 'true', allowed_directories: '[/data]' } } }))
    expect(text).toContain('data-testid="data-source-policy-blocked-allow_writes"')
    expect(text).toContain('[/data]')
    expect(text).toContain('in the file')
    expect(text).toContain(BLOCKED_NOTE.replace('<name>', '&lt;name&gt;'))
    expect(renderToStaticMarkup(PolicyView({ policy: { origin: 'file', fields: {}, blocked: {} } }))).toContain('data-testid="data-source-policy-blocked-none"')
  })

  it('shows nothing for a file that did not load', () => {
    expect(renderToStaticMarkup(PolicyView({ policy: null }))).toBe('')
    expect(renderToStaticMarkup(PolicyView({ policy: undefined }))).toBe('')
  })
})

describe('a data source on a host off the outbound list', () => {
  it('offers the entry the Gateway gave with the refusal, and nothing for another refusal', () => {
    const refused = new ApiError(409, 'pg77.example.invalid:5432 is not on the outbound list', { error: 'x', outbound: { destination: 'pg77.example.invalid:5432', entry: 'tcp://pg77.example.invalid:5432' } })
    expect(outboundOffer(refused)).toEqual({ destination: 'pg77.example.invalid:5432', entry: 'tcp://pg77.example.invalid:5432' })
    expect(outboundOffer(new ApiError(409, 'changed', { error: 'changed by someone else' }))).toBeNull()
    expect(outboundOffer(new TypeError('failed to fetch'))).toBeNull()
    expect(outboundOffer(null)).toBeNull()
  })

  it('adds the entry to the list it read, keeping the others, and adds nothing already there', async () => {
    const get = vi.spyOn(gatewayApi.outbound, 'get').mockResolvedValue({ restricted: true, entries: ['tcp://s:1433'], additions: [] })
    const set = vi.spyOn(gatewayApi.outbound, 'set').mockResolvedValue({ restricted: true, entries: [], additions: [] })
    await addOutboundEntry('tcp://pg77.example.invalid:5432')
    expect(set).toHaveBeenCalledWith(['tcp://s:1433', 'tcp://pg77.example.invalid:5432'], true)
    set.mockClear()
    await addOutboundEntry('tcp://s:1433')
    expect(set).not.toHaveBeenCalled()
    get.mockRestore(); set.mockRestore()
  })
})
