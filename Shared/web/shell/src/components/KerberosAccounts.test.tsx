import { isValidElement, type ReactElement, type ReactNode } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it, vi } from 'vitest'
import { ApiError } from '../api/http'
import { KerberosAccountsView, type KerberosAccountsViewProps } from './KerberosAccounts'
import { emptyKerberosForm, kerberosExpiry, kerberosFormProblem, kerberosList, type KerberosAccountItem } from './kerberosAccountForm'

const etl: KerberosAccountItem = {
  name: 'etl', account: 'svc-etl', principal: 'svc-etl@CORP.EXAMPLE.COM', realm: 'CORP.EXAMPLE.COM', domain: 'corp.example.com', kdcs: [],
  key_version: 3, encryption_types: ['aes256-cts-hmac-sha1-96', 'aes128-cts-hmac-sha1-96'], spns: ['HTTP/app.corp.example.com'],
  created: '2026-12-01T10:00:00Z', created_by: 'ada', password_expires: '2027-03-01T00:00:00Z',
}
const filled = { name: 'etl', account: 'svc-etl', domain: 'corp.example.com', password: 'pw', kdcs: '', spns: '' }

const props = (over: Partial<KerberosAccountsViewProps> = {}): KerberosAccountsViewProps => ({
  accounts: [etl], loading: false, error: null, canEdit: true, form: emptyKerberosForm, busy: false, checks: {}, removing: null,
  onForm: () => {}, onSave: () => {}, onCheck: () => {}, onRenew: () => {}, onAskRemove: () => {}, onRemove: () => {}, now: new Date('2026-12-16T00:00:00Z'), ...over,
})

/** The first element with this test id in an element tree (the view is a plain function, so its tree can be walked and its handlers called). */
function find(node: ReactNode, testId: string): ReactElement<Record<string, unknown>> | undefined {
  if (Array.isArray(node)) { for (const child of node) { const found = find(child, testId); if (found) return found } return undefined }
  if (!isValidElement(node)) return undefined
  const element = node as ReactElement<Record<string, unknown>>
  if (element.props['data-testid'] === testId) return element
  return find(element.props.children as ReactNode, testId)
}

const html = (over?: Partial<KerberosAccountsViewProps>) => renderToStaticMarkup(KerberosAccountsView(props(over)))
const press = (over: Partial<KerberosAccountsViewProps>, testId: string) => (find(KerberosAccountsView(props(over)), testId)!.props.onClick as () => void)()

describe('the Kerberos account form', () => {
  it('names the first field still missing, and nothing once the four are there', () => {
    expect(kerberosFormProblem(emptyKerberosForm)).toContain('name')
    expect(kerberosFormProblem({ ...filled, account: ' ' })).toContain('sAMAccountName')
    expect(kerberosFormProblem({ ...filled, domain: '' })).toContain('domain')
    expect(kerberosFormProblem({ ...filled, password: '' })).toContain('is not kept')
    expect(kerberosFormProblem(filled)).toBeNull()
  })

  it('reads KDCs and service names one per line or separated by commas', () => {
    expect(kerberosList(' dc1.corp.example.com, dc2.corp.example.com:88\n\n dc3 ')).toEqual(['dc1.corp.example.com', 'dc2.corp.example.com:88', 'dc3'])
    expect(kerberosList('')).toEqual([])
  })

  it('says when the password expires, and that an expired one must be entered again', () => {
    const now = new Date('2026-12-16T00:00:00Z')
    expect(kerberosExpiry(null, now)).toBe('does not expire')
    expect(kerberosExpiry('2027-03-01T00:00:00Z', now)).toBe('expires 2027-03-01')
    expect(kerberosExpiry('2026-12-01T00:00:00Z', now)).toContain('enter the new password')
  })

  it('makes the keytab only when the form is complete, and the password field hides what is typed', () => {
    expect(find(KerberosAccountsView(props()), 'kerberos-save')!.props.disabled).toBe(true)
    expect(find(KerberosAccountsView(props({ form: filled })), 'kerberos-save')!.props.disabled).toBe(false)
    expect(find(KerberosAccountsView(props({ form: filled, busy: true })), 'kerberos-save')!.props.disabled).toBe(true)
    expect(find(KerberosAccountsView(props()), 'kerberos-password')!.props.type).toBe('password')
    const onSave = vi.fn()
    press({ form: filled, onSave }, 'kerberos-save')
    expect(onSave).toHaveBeenCalledTimes(1)
  })
})

describe('the Kerberos accounts of a service', () => {
  it('lists each account with its principal, service names, keys and password expiry, never a key', () => {
    const text = html()
    expect(text).toContain('svc-etl@CORP.EXAMPLE.COM')
    expect(text).toContain('HTTP/app.corp.example.com')
    expect(text).toContain('KDCs found by DNS')
    expect(text).toContain('aes256-cts-hmac-sha1-96, aes128-cts-hmac-sha1-96, key version 3')
    expect(text).toContain('expires 2027-03-01')
    expect(text).toContain('by ada, 2026-12-01')
    expect(html({ accounts: [] })).toContain('kerberos-none')
  })

  it('checks an account and shows the answer in words', () => {
    const onCheck = vi.fn()
    press({ onCheck }, 'kerberos-check')
    expect(onCheck).toHaveBeenCalledWith('etl')
    const failed = html({ checks: { etl: { ok: false, message: 'The domain has key version 4; enter the new password.', key_version: 3, domain_key_version: 4, password_expires: null, kdc: 'dc1' } } })
    expect(failed).toContain('enter the new password')
    expect(failed).toContain('data-ok="false"')
  })

  it('fills the form from an account for its new password, without a password', () => {
    const onRenew = vi.fn()
    press({ onRenew }, 'kerberos-renew')
    expect(onRenew).toHaveBeenCalledWith(etl)
  })

  it('asks before it deletes, and names what deleting does', () => {
    const onAskRemove = vi.fn()
    press({ onAskRemove }, 'kerberos-remove')
    expect(onAskRemove).toHaveBeenCalledWith('etl')
    expect(html({ removing: 'etl' })).toContain('connections that name etl stop signing in')
    const onRemove = vi.fn()
    press({ removing: 'etl', onRemove }, 'kerberos-remove-go')
    expect(onRemove).toHaveBeenCalledWith('etl')
  })

  it('gives someone without the admin role nothing to press', () => {
    const text = html({ canEdit: false, accounts: undefined })
    expect(text).toContain('kerberos-why')
    expect(text).not.toContain('kerberos-form')
    expect(text).not.toContain('kerberos-check"')
  })

  it('shows loading and the service\'s own refusal', () => {
    expect(html({ accounts: undefined, loading: true })).toContain('kerberos-loading')
    expect(html({ accounts: undefined, error: new ApiError(422, 'The domain refused the password of svc-etl.', null) })).toContain('The domain refused the password of svc-etl.')
  })
})
