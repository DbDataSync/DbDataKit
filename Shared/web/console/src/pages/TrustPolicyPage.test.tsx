import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { TrustPolicyView, type TrustPolicyViewProps } from './TrustPolicyPage'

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
})
