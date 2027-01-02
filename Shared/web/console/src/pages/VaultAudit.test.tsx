import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import type { VaultAuditSearched } from '../api'
import { chosenSettings, searchTime, VaultAuditFoundView } from './VaultAudit'

const found = (over: Partial<VaultAuditSearched>): VaultAuditSearched => ({
  zone: 'main', node: 'v1.example.com', truncated: false, problem: null, notSearched: [],
  entries: [{ time: '2026-12-29T05:00:00Z', name: 'spiffe://suite.test/runner/eu/rn1', commonName: 'runner rn1', role: 'dbdatakit-read-runner-eu', serial: '7', operation: 'read', path: 'secret/data/connections/erp/login', allowed: true, error: null, remoteAddress: '10.0.0.2' }],
  ...over,
})

const html = (f: VaultAuditSearched) => renderToStaticMarkup(<VaultAuditFoundView found={f} />)

describe('the vault audit log', () => {
  it('lists each request with its certificate, path and result', () => {
    const text = html(found({}))

    expect(text).toContain('spiffe://suite.test/runner/eu/rn1')
    expect(text).toContain('secret/data/connections/erp/login')
    expect(text).toContain('Allowed')
    expect(text).toContain('Searched the node of the zone &#x27;main&#x27; on v1.example.com.')
  })

  it('names the nodes whose logs it did not search', () => {
    expect(html(found({ notSearched: ['v2.example.com'] }))).toContain('Not searched: the node on v2.example.com.')
  })

  it('says why nothing could be searched', () => {
    const text = html(found({ node: null, zone: null, entries: [], problem: 'The host of this machine runs no vault node.' }))

    expect(text).toContain('data-testid="vault-audit-problem"')
    expect(text).not.toContain('vault-audit-rows')
    expect(text).not.toContain('No request matches')
  })

  it('saves an empty field as no syslog server', () => {
    expect(chosenSettings('30', '  ', '')).toEqual({ days: 30, syslog: null, syslogCa: null })
    expect(chosenSettings('90', ' tls://logs:6514 ', 'PEM\n')).toEqual({ days: 90, syslog: 'tls://logs:6514', syslogCa: 'PEM' })
  })

  it('sends a time the reader chose as an instant', () => {
    expect(searchTime('')).toBe('')
    expect(searchTime('2026-12-29T08:00')).toBe(new Date('2026-12-29T08:00').toISOString())
  })
})
