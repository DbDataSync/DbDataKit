import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { OtherGroupHomeWarning, SignInAddressesView } from './pages/SignInAddresses'
import { signInAddresses } from './signInAddresses'
import type { SignInElsewhere } from './types'

const sign: SignInElsewhere = {
  home: 'https://identity.example.com/-/identity', client_id: 'apps',
  callbacks: [{ name: 'sales.example.com', url: 'https://sales.example.com/-/apps/-/callback' }, { name: 'north.example.com', url: 'https://north.example.com/-/apps/-/callback' }],
}
const home = { server: 'edge', issuer: 'https://Identity.example.com/-/identity/' }
const client = (redirect_uris: string[]) => [{ id: 'apps', redirect_uris }]
const html = (state: ReturnType<typeof signInAddresses>) => renderToStaticMarkup(createElement(SignInAddressesView, { sign, state, busy: false, onAdd: () => {} }))

describe('the return addresses of a home elsewhere', () => {
  it('warns and names each address the client does not have, and offers to add them', () => {
    const state = signInAddresses(sign, home, client([sign.callbacks[0].url]), null)
    expect(state).toMatchObject({ checked: true, missing: [sign.callbacks[1].url] })
    const text = html(state)
    expect(text).toContain('data-testid="sign-in-addresses-missing"')
    expect(text).toContain('data-testid="sign-in-addresses-add"')
    expect(text).toContain(sign.callbacks[1].url)
  })

  it('says nothing is wrong once every address is registered', () => {
    const text = html(signInAddresses(sign, home, client(sign.callbacks.map((c) => c.url)), null))
    expect(text).not.toContain('sign-in-addresses-missing')
    expect(text).not.toContain('sign-in-addresses-add')
    expect(text).not.toContain('sign-in-addresses-unchecked')
    expect(text).toContain(sign.callbacks[0].url)
  })

  it('lists the addresses and says why it cannot check them: another home, no home, a refused read, no such client', () => {
    for (const state of [
      signInAddresses(sign, { server: 'edge', issuer: 'https://other.example.com/-/identity' }, client([]), null),
      signInAddresses(sign, null, null, null),
      signInAddresses(sign, home, null, "'app-client list' needs the role 'admin'"),
      signInAddresses(sign, home, [], null),
    ]) {
      expect(state.checked).toBe(false)
      const text = html(state)
      expect(text).toContain('data-testid="sign-in-addresses-unchecked"')
      expect(text).toContain(sign.callbacks[1].url)
      expect(text).not.toContain('sign-in-addresses-add')
    }
  })
})

describe('a home of another group', () => {
  it('warns that the apps get no token or data, and says nothing for the group\'s own', () => {
    const warning = (other_group: boolean) => renderToStaticMarkup(createElement(OtherGroupHomeWarning, { sign: { ...sign, other_group } }))
    expect(warning(true)).toContain('data-testid="apps-home-other-group"')
    expect(warning(true)).toContain(sign.home)
    expect(warning(false)).toBe('')
  })
})
