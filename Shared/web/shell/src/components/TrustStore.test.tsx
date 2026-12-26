import { isValidElement, type ReactElement, type ReactNode } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it, vi } from 'vitest'
import { ApiError } from '../api/http'
import { TrustStoreView, type TrustState, type TrustStoreViewProps } from './TrustStore'
import { policyText } from './trustPolicy'

const state: TrustState = {
  kind: 'app',
  required: true,
  test_group: false,
  keys: [
    { key_id: '0123456789abcdef', public_key: 'A'.repeat(43), since: '2026-11-01T10:00:00Z', retired: false, retired_at: null },
    { key_id: 'fedcba9876543210', public_key: 'B'.repeat(43), since: '2026-10-01T10:00:00Z', retired: true, retired_at: '2026-11-01T10:00:00Z' },
  ],
}

const props = (over: Partial<TrustStoreViewProps> = {}): TrustStoreViewProps => ({
  kind: 'app', state, loading: false, error: null, canEdit: true, policyEditable: true, busy: false, onToggleRequired: () => {}, ...over,
})

/** The first element with this test id in an element tree (the view is a plain function, so its tree can be walked and its handlers called). */
function find(node: ReactNode, testId: string): ReactElement<Record<string, unknown>> | undefined {
  if (Array.isArray(node)) { for (const child of node) { const found = find(child, testId); if (found) return found } return undefined }
  if (!isValidElement(node)) return undefined
  const element = node as ReactElement<Record<string, unknown>>
  if (element.props['data-testid'] === testId) return element
  return find(element.props.children as ReactNode, testId)
}

const html = (over?: Partial<TrustStoreViewProps>) => renderToStaticMarkup(TrustStoreView(props(over)))

describe('the signature policy in words', () => {
  it('says what a required, an optional and a test group mean', () => {
    expect(policyText('app', true, false)).toContain('is refused and the version that serves stays')
    expect(policyText('app', false, false)).toContain('turned the requirement off')
    expect(policyText('app', false, true)).toContain('test group')
  })
})

describe('the publisher keys of one kind', () => {
  it('lists the keys the policy names, since when, and marks one the signer replaced', () => {
    const text = html()
    expect(text).toContain('Publisher keys for app')
    expect(text).toContain('0123456789abcdef')
    expect(text).toContain('2026-11-01')
    expect(text).toContain('signs new versions')
    expect(text).toContain('replaced 2026-11-01: versions it signed stay, new ones are refused')
    expect(text).toContain('data-value="true"')
    expect(text).toContain('dbdatakit signer replace-keys')
  })

  it('has no way to add or revoke a key: the keys are the policy\'s', () => {
    for (const canEdit of [true, false]) {
      const text = html({ canEdit })
      expect(text).not.toContain('trust-app-add')
      expect(text).not.toContain('trust-app-revoke')
    }
  })

  it('says that no key means every signed publish is refused where signatures are required', () => {
    expect(html({ state: { ...state, keys: [] } })).toContain('every signed publish of it is refused')
    expect(html({ state: { ...state, keys: [], required: false } })).not.toContain('refused until')
  })

  it('shows the requirement switch only where the server has one, names the opposite action, and calls it', () => {
    expect(find(TrustStoreView(props()), 'trust-app-toggle')!.props.children).toBe('Make signatures optional')
    expect(find(TrustStoreView(props({ state: { ...state, required: false } })), 'trust-app-toggle')!.props.children).toBe('Require signatures')
    expect(html({ policyEditable: false })).not.toContain('trust-app-toggle')
    expect(find(TrustStoreView(props({ canEdit: false })), 'trust-app-toggle')!.props.disabled).toBe(true)
    const onToggleRequired = vi.fn()
    ;(find(TrustStoreView(props({ onToggleRequired })), 'trust-app-toggle')!.props.onClick as () => void)()
    expect(onToggleRequired).toHaveBeenCalledTimes(1)
  })

  it('shows loading and the server\'s own refusal', () => {
    expect(html({ state: null, loading: true })).toContain('trust-app-loading')
    expect(html({ state: null, error: new ApiError(403, 'This needs the admin role.', null) })).toContain('This needs the admin role.')
  })
})
