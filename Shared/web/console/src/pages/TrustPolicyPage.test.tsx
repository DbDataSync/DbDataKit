import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { TrustPolicyView, TrustZonesView, type TrustPolicyViewProps } from './TrustPolicyPage'

const policy = { yaml: 'schema: trust-policy/1\nrules: []\n', problem: null, sequence: 42, file: 'trust-policy.yaml' }
const props = (over: Partial<TrustPolicyViewProps> = {}): TrustPolicyViewProps =>
  ({ policy, text: policy.yaml, isAdmin: true, saving: false, saved: false, failure: null, onChange: () => {}, onSave: () => {}, ...over })

describe('the trust policy screen', () => {
  it('shows the text and the number last published, and saves only a changed text', () => {
    const html = renderToStaticMarkup(TrustPolicyView(props()))
    expect(html).toContain('published as number 42')
    expect(html).toContain('schema: trust-policy/1')
    expect(html).toMatch(/data-testid="trust-policy-save"[^>]*disabled|disabled[^>]*data-testid="trust-policy-save"/)
    expect(renderToStaticMarkup(TrustPolicyView(props({ text: policy.yaml + '# changed\n' })))).not.toMatch(/disabled[^>]*data-testid="trust-policy-save"|data-testid="trust-policy-save"[^>]*disabled/)
  })

  it('says why a text was not saved, and why the file on disk does not read', () => {
    expect(renderToStaticMarkup(TrustPolicyView(props({ failure: 'trust-policy.yaml line 3: a rule has exactly one of ...' })))).toContain('Not saved: trust-policy.yaml line 3')
    expect(renderToStaticMarkup(TrustPolicyView(props({ policy: { ...policy, problem: 'line 2: bad' } })))).toContain('keep the policy last published: line 2: bad')
  })

  it('is read-only for someone who is not an administrator', () => {
    const html = renderToStaticMarkup(TrustPolicyView(props({ isAdmin: false })))
    expect(html).toContain('An administrator changes the policy.')
    expect(html).not.toContain('trust-policy-save')
  })

  it('lists each zone with where it keeps its secrets and the machines of its nodes, warning of one that has not joined', () => {
    const html = renderToStaticMarkup(TrustZonesView({
      zones: {
        problem: null,
        zones: [
          { name: 'work', groups: ['runner/eu'], secrets: ['db/*'], copyTo: [], provider: 'openbao', nodes: [
            { machine: 'console.example.com', voter: true, consoleMachine: true, joined: true },
            { machine: 'runner-2.example.com', voter: true, consoleMachine: false, joined: false },
            { machine: 'runner-3.example.com', voter: false, consoleMachine: false, joined: true },
          ] },
          { name: 'cloud', groups: ['gateway/azure'], secrets: ['web/*'], copyTo: [], provider: 'azure-key-vault', nodes: [] },
        ],
      },
    }))
    expect(html).toContain('OpenBao, run by the suite')
    expect(html).toContain('Azure Key Vault, run by you')
    expect(html).toContain('(the console&#x27;s machine)')
    expect(html).toContain('(does not vote)')
    expect(html.match(/trust-zone-node-not-joined/g)).toHaveLength(1)
    expect(html).toContain('runner-2.example.com<span data-tone="warn" data-testid="trust-zone-node-not-joined"> has not joined the console')
    expect(html).toContain('the vault&#x27;s own servers')
    expect(html).not.toContain('trust-zone-no-node')
  })

  it('warns of an OpenBao zone whose policy names no machine, where no node runs', () => {
    const html = renderToStaticMarkup(TrustZonesView({
      zones: { problem: null, zones: [{ name: 'main', groups: [], secrets: ['*'], copyTo: [], provider: 'openbao', nodes: [] }] },
    }))
    expect(html).toContain('data-testid="trust-zone-no-node"')
    expect(html).toContain('no machine named, so no node runs')
  })
})
