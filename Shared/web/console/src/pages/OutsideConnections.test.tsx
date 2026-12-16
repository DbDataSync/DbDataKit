import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import type { OutsideConnection } from '../outsideConnections'
import { AnyHostBadge, ConnectionHosts } from './OutsideConnections'

const vendor: OutsideConnection = {
  name: 'vendor', file: 'connections/vendor.yml', yaml: '', kind: 'http', endpoint: 'https://api.vendor.com', signIn: 'api_key', cloud: null, diagnostics: [], secrets: [], secretReferences: {},
}

describe('the hosts of an API connection on the screen', () => {
  it('labels an open connection "Reaches any host" on its row and in the editor, and says where it opens', () => {
    const open = { ...vendor, reachesAnyHost: true, hosts: { extra: ['*'], deny: ['backup.blob.core.windows.net'], signIn: [] } }

    expect(renderToStaticMarkup(<AnyHostBadge connection={open} />)).toContain('Reaches any host')
    const editor = renderToStaticMarkup(<ConnectionHosts connection={open} />)
    expect(editor).toContain('data-testid="outside-editor-any-host"')
    expect(editor).toContain('connections.allow_any_host: true')
    expect(editor).toContain('never backup.blob.core.windows.net')
  })

  it('shows no label for a connection with a host list, and says which hosts it reaches and which get the sign-in', () => {
    const listed = { ...vendor, reachesAnyHost: false, hosts: { extra: ['files.vendor-cdn.net'], deny: [], signIn: [] } }

    expect(renderToStaticMarkup(<AnyHostBadge connection={listed} />)).toBe('')
    const editor = renderToStaticMarkup(<ConnectionHosts connection={listed} />)
    expect(editor).not.toContain('Reaches any host')
    expect(editor).toContain('also reaches files.vendor-cdn.net; the sign-in goes to the endpoint&#x27;s host alone')
  })

  it('says nothing for a connection that reaches its endpoint\'s host alone', () => {
    expect(renderToStaticMarkup(<ConnectionHosts connection={vendor} />)).toBe('')
    expect(renderToStaticMarkup(<AnyHostBadge connection={vendor} />)).toBe('')
  })
})
