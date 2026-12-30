import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { authorityOf, EMPTY_UPSTREAM, upstreamEdit, upstreamForm } from './upstream'
import { UpstreamSignInView, type UpstreamSignInViewProps } from './UpstreamSignIn'

const props = (over: Partial<UpstreamSignInViewProps> = {}): UpstreamSignInViewProps => ({
  form: EMPTY_UPSTREAM, dirty: false, busy: false, note: '', refusal: null, saved: null, onForm: () => {}, onNote: () => {}, onSave: () => {}, ...over,
})

describe('the sign-ins from outside the identity home', () => {
  it('reads them from what the Gateway says server.yaml sets', () => {
    expect(upstreamForm({ 'identity.windows.enabled': false, 'identity.entra.authority': '', 'identity.entra.clientId': '', 'identity.entra.clientSecret': '' })).toEqual(EMPTY_UPSTREAM)
    const form = upstreamForm({ 'identity.windows.enabled': true, 'identity.windows.ldap': ['dc1', 'dc2:3269'], 'identity.entra.clientId': 'app' })
    expect(form.windows).toBe(true)
    expect(form.controllers).toBe('dc1 dc2:3269')
    expect(form.entra).toBe(true)
  })

  it('takes a tenant id or an issuer address', () => {
    expect(authorityOf(' 11111111-2222-3333-4444-555555555555 ')).toBe('https://login.microsoftonline.com/11111111-2222-3333-4444-555555555555/v2.0')
    expect(authorityOf('https://login.microsoftonline.com/t/v2.0')).toBe('https://login.microsoftonline.com/t/v2.0')
    expect(authorityOf('')).toBe('')
  })

  it('writes what is on, removes what was emptied and leaves alone what was never set', () => {
    expect(upstreamEdit(EMPTY_UPSTREAM, EMPTY_UPSTREAM)).toEqual({ set: {}, list: {}, remove: [] })
    const windows = { ...EMPTY_UPSTREAM, windows: true, kerberosAccount: 'web', controllers: 'dc1, dc2:3269' }
    expect(upstreamEdit(windows, EMPTY_UPSTREAM)).toEqual({ set: { 'identity.windows.enabled': true, 'identity.windows.kerberosAccount': 'web' }, list: { 'identity.windows.ldap': ['dc1', 'dc2:3269'] }, remove: [] })
    expect(upstreamEdit({ ...windows, windows: false }, windows).set).toEqual({ 'identity.windows.enabled': false })
    const entra = { ...EMPTY_UPSTREAM, entra: true, tenant: 't', clientId: 'app', clientSecret: 'vault:corp/entra' }
    expect(upstreamEdit(entra, EMPTY_UPSTREAM).set).toEqual({ 'identity.entra.authority': 'https://login.microsoftonline.com/t/v2.0', 'identity.entra.clientId': 'app', 'identity.entra.clientSecret': 'vault:corp/entra' })
    expect(upstreamEdit({ ...entra, entra: false }, entra).remove).toEqual(['identity.entra'])
  })

  it('asks for the fields of what is turned on, and says why a save was refused', () => {
    const off = renderToStaticMarkup(<UpstreamSignInView {...props()} />)
    expect(off).not.toContain('identity-windows-account')
    expect(off).not.toContain('identity-entra-secret')
    const on = renderToStaticMarkup(<UpstreamSignInView {...props({ form: { ...EMPTY_UPSTREAM, windows: true, entra: true }, refusal: { message: 'refused', diagnostics: [{ code: 'DBP-9', severity: 'error', key: 'Identity.Entra.ClientSecret', file: '/x/config/server.yaml', line: 3, column: 1, message: 'must be a vault reference', fix: null }] } })} />)
    expect(on).toContain('identity-windows-account')
    expect(on).toContain('identity-entra-secret')
    expect(on).toContain('must be a vault reference')
    expect(on).toContain('server.yaml')
  })
})
