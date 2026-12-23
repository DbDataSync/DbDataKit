import { expect, test } from '@playwright/test'
import { signInNewAdmin } from './people'

// The identity home is administered through the management API of the Gateway that serves it, and the console shows its screens through the relay: an administrator lists and
// removes a role assignment and an external group mapping on the home of the Gateway the console joined at first run (so this file sorts after `first-run`).

test('an administrator lists and removes a role assignment and an external group mapping on the identity home through the console', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Grace Hopper', `grace-${Date.now()}@example.com`)
  const api = page.request
  await expect.poll(async () => (await api.get('/api/identity/home')).status(), { timeout: 60_000, message: 'the console has no identity home: no Gateway has joined' }).toBe(200)
  const home = (await (await api.get('/api/identity/home')).json()) as { server: string }
  const relay = `/relay/${encodeURIComponent(home.server)}/api/v1/identity`

  // what there is to administer: a service account with a role on a server, and an Entra group mapped to a role on another
  const accountName = `nightly-refresh-${Date.now()}`
  const group = `7f3c1b0e-0000-4b1d-9c11-${String(Date.now()).slice(-12).padStart(12, '0')}`
  const account = await api.post(`${relay}/service-accounts`, { data: { name: accountName } })
  expect(account.status(), await account.text()).toBe(200)
  const assigned = await api.post(`${relay}/assignments`, { data: { user: ((await account.json()) as { id: string }).id, server: 'build-1', roles: ['operator'] } })
  expect(assigned.status(), await assigned.text()).toBe(200)
  const mapped = await api.post(`${relay}/group-mappings`, { data: { source: 'entra', group, server: 'build-2', roles: ['viewer'] } })
  expect(mapped.status(), await mapped.text()).toBe(200)

  await page.goto(`/servers/${encodeURIComponent(home.server)}/identity-home`)
  await expect(page.getByTestId('identity-admin')).toBeVisible()

  // the role assignment, listed through the relay, and removed
  const assignment = page.getByTestId(`identity-assignment-${accountName}`)
  await expect(assignment).toContainText('build-1')
  await expect(assignment).toContainText('operator')
  const removed = page.waitForResponse((r) => r.url().includes('/api/v1/identity/assignments/') && r.request().method() === 'DELETE')
  await assignment.getByTestId('identity-assignment-remove').click()
  expect((await removed).status()).toBe(204)
  await expect(assignment).toHaveCount(0)

  // the external group mapping, likewise
  const mapping = page.getByTestId(`identity-mapping-${group}`)
  await expect(mapping).toContainText('entra')
  await expect(mapping).toContainText('build-2')
  await mapping.getByTestId('identity-mapping-remove').click()
  await expect(mapping).toHaveCount(0)

  // gone at the home itself; the service account is kept
  await page.reload()
  await expect(page.getByTestId('identity-admin')).toBeVisible()
  await expect(page.getByTestId(`identity-mapping-${group}`)).toHaveCount(0)
  const mappings = (await (await api.get(`${relay}/group-mappings`)).json()) as { group_mappings: { group: string }[] }
  expect(mappings.group_mappings.map((m) => m.group)).not.toContain(group)
  const accounts = (await (await api.get(`${relay}/service-accounts`)).json()) as { service_accounts: { name: string }[] }
  expect(accounts.service_accounts.map((a) => a.name)).toContain(accountName)
})
