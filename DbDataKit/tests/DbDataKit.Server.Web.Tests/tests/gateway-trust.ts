import { expect, type Page, type Route } from '@playwright/test'
import { PRODUCT } from '../../../../Shared/web/shell/src/products'

// The Gateway's Publishers screen (the publisher keys the suite's policy names, per serving kind), against a Gateway whose relay is mocked in the page
// (the Gateway side, with the roles, the Ed25519 check and the audit, is State.Api.Tests' DefinitionsApiTests and DbDataGateway.Tests). The keys come
// from the policy, so the mock answers the same keys for every kind and keeps only the requirement per kind, the group's mode and every body the
// screen sent.

const SERVER = 'gw-1'
const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
const CURRENT = { key_id: 'c'.repeat(16), public_key: 'Ab3_'.repeat(10) + 'Ab3', since: '2026-12-20T08:00:00Z', retired: false, retired_at: null }
const REPLACED = { key_id: 'r'.repeat(16), public_key: 'Z'.repeat(43), since: '2026-11-01T08:00:00Z', retired: true, retired_at: '2026-12-20T08:00:00Z' }

export interface TrustMock { sent: Record<string, unknown[]>; required: Map<string, boolean>; group: { mode: 'test' | 'production' } }

export async function mockGateway(page: Page): Promise<TrustMock> {
  const mock: TrustMock = { sent: {}, required: new Map(), group: { mode: 'production' } }
  await page.route('**/api/instances', (route) => route.request().method() === 'GET'
    ? json(route, [{ id: SERVER, name: 'Trust gateway', url: 'https://gateway.invalid', product: PRODUCT.gateway, version: '1', apiVersion: 1, reachable: true, ready: true, problem: null, pairedAt: null }])
    : route.fallback())
  await page.route(`**/relay/${SERVER}/api/v1/**`, async (route) => {
    const request = route.request()
    const method = request.method()
    const tail = decodeURIComponent(new URL(request.url()).pathname.slice(`/relay/${SERVER}/api/v1/`.length))
    const body = method === 'PUT' || method === 'POST' ? request.postDataJSON() as Record<string, any> | null : undefined
    if (method !== 'GET') (mock.sent[`${method} ${tail}`] ??= []).push(body ?? null)
    const parts = tail.split('/')
    if (parts[0] === 'trust' && parts.length === 2 && method === 'GET') {
      const kind = parts[1]
      return json(route, { kind, required: mock.required.get(kind) ?? mock.group.mode === 'production', test_group: mock.group.mode === 'test', keys: kind === 'dashboard' ? [] : [REPLACED, CURRENT] })
    }
    if (parts[0] === 'settings' && parts[1] === 'signatures' && method === 'PUT') { mock.required.set(parts[2], body!.required); return json(route, { kind: parts[2], required: body!.required }) }
    if (parts[0] === 'settings' && parts[1] === 'group' && method === 'PUT') { mock.group.mode = body!.mode; mock.required.clear(); return json(route, { mode: body!.mode }) }
    return json(route, { error: 'There is no such call.' }, 404)
  })
  return mock
}

/**
 * The screen lists a card for every kind a publisher can send, each with the keys the policy names: the current key signs new versions and a replaced one
 * says that versions it signed stay; a kind with no key says so; nothing on the screen adds or revokes a key; the requirement is switched per kind and
 * the group is marked a test group, which makes signatures optional.
 */
export async function trustStory(page: Page) {
  const outside: string[] = []
  const origin = new URL(page.url()).origin
  page.on('request', (request) => { if (/^https?:/.test(request.url()) && !request.url().startsWith(origin)) outside.push(request.url()) })
  const mock = await mockGateway(page)

  await page.goto(`/servers/${SERVER}/trust`)
  await expect(page.getByTestId('gateway-trust')).toBeVisible()
  await expect(page.getByTestId('trust-store')).toHaveCount(9)
  await expect(page.getByTestId('trust-group')).toContainText('production group')
  await expect(page.getByTestId('trust-app-required')).toHaveAttribute('data-value', 'true')

  // the keys the policy names, the replaced one marked
  await expect(page.getByTestId('trust-app-key')).toHaveCount(2)
  await expect(page.locator(`[data-testid="trust-app-key"][data-key-id="${CURRENT.key_id}"]`)).toContainText('signs new versions')
  await expect(page.locator(`[data-testid="trust-app-key"][data-key-id="${REPLACED.key_id}"]`)).toHaveAttribute('data-retired', 'true')
  await expect(page.locator(`[data-testid="trust-app-key"][data-key-id="${REPLACED.key_id}"]`)).toContainText('versions it signed stay')
  await expect(page.getByTestId('trust-app-source')).toContainText('dbdatakit signer replace-keys')
  await expect(page.getByTestId('trust-dashboard-none')).toContainText('names no publisher key here yet')
  // the screen has nothing that adds or revokes a key
  await expect(page.getByTestId('trust-app-add')).toHaveCount(0)
  await expect(page.getByTestId('trust-app-revoke')).toHaveCount(0)

  // the requirement of one kind
  await page.getByTestId('trust-dashboard-toggle').click()
  await expect(page.getByTestId('trust-dashboard-required')).toHaveAttribute('data-value', 'false')
  expect(mock.sent['PUT settings/signatures/dashboard']?.at(-1)).toEqual({ required: false })
  await expect(page.getByTestId('trust-app-required')).toHaveAttribute('data-value', 'true')

  // a test group makes signatures optional where an administrator has not said otherwise
  await page.getByTestId('trust-group-toggle').click()
  await expect(page.getByTestId('trust-group')).toContainText('test group')
  await expect(page.getByTestId('trust-app-required')).toHaveAttribute('data-value', 'false')
  expect(mock.sent['PUT settings/group']?.at(-1)).toEqual({ mode: 'test' })
  expect(Object.keys(mock.sent).filter((call) => call.includes('trust/'))).toEqual([])
  expect(outside).toEqual([])
}
