import { expect, test, type Route } from '@playwright/test'
import { signInNewAdmin } from './people'

// The Agents page's MCP clients tab on the real console, the one place a token is made: a person registers a client through an external model connection they pick, is issued a token with the endpoint and the
// Authorization line to configure the agent with, and finds no token form on the Approvals tab. The tester is one of the console's own administrators, whom the identity home makes no token for,
// so the client is registered for a service account of the home, as an administrator may; an administrator sets the rule of that connection to refuse from the client's card,
// and the record shows a refused call of the client. The console has no operation that reads data, so the refused call itself is mocked in the page (the record's rows); the refusal on the host is
// `DbDataKit.Server.Tests` ConsoleMcpTests, and the registration's refusals are McpClientsTests. A registration that names no connection is refused by the real console here, with one connection and with two.
// It invites a console administrator as `identity-admin.spec.ts` does, so its name sorts after `first-run` and `identity-home` (which spend the first-run invitation).
const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })

const external = (name: string) => `schema: connection/2\nkind: model-provider\nname: ${name}\nmodel_provider:\n  provider: external\n  locality: cloud\n`

test('a client is registered through the connection picked, its rule is set to refuse, its refused call is in the record, and a registration naming no connection is refused naming the field', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Client Tester', `clients-${Date.now()}@example.com`)
  const [first, second] = ['e2e-outside-agents', 'e2e-outside-agents-two']
  const api = page.request
  const policyBefore = (await (await api.get('/api/agents/policy')).json()).yaml as string

  // with one external connection, a registration that names none is refused naming the field; the only connection is not taken for it
  expect((await api.put(`/api/outside-connections/${first}`, { data: { yaml: external(first) } })).status()).toBe(200)
  const unnamed = await api.post('/api/agents/clients', { data: { name: 'no-connection' } })
  expect(unnamed.status()).toBe(400)
  expect((await unnamed.json()).error).toContain("'connection' is required")

  // with two, the refusal names the field and both choices
  expect((await api.put(`/api/outside-connections/${second}`, { data: { yaml: external(second) } })).status()).toBe(200)
  const either = await api.post('/api/agents/clients', { data: { name: 'no-connection' } })
  expect(either.status()).toBe(400)
  const why = (await either.json()).error as string
  expect(why).toContain("'connection' is required")
  expect(why).toContain(`'${first}'`)
  expect(why).toContain(`'${second}'`)

  // a service account of the home, with a role in the console's app, for the client to be registered for
  await expect.poll(async () => (await api.get('/api/identity/home')).status(), { timeout: 60_000, message: 'the console has no identity home: no Gateway has joined' }).toBe(200)
  const home = (await (await api.get('/api/identity/home')).json()) as { server: string; app: string }
  const accountName = `e2e-nightly-${Date.now()}`
  const account = await api.post(`/relay/${encodeURIComponent(home.server)}/api/v1/identity/service-accounts`, { data: { name: accountName } })
  expect(account.status(), await account.text()).toBe(200)
  const assigned = await api.post(`/relay/${encodeURIComponent(home.server)}/api/v1/identity/assignments`, { data: { user: ((await account.json()) as { id: string }).id, app: home.app, roles: ['viewer'] } })
  expect(assigned.status(), await assigned.text()).toBe(200)

  // the screen asks for the connection: nothing is registered until one is picked
  await page.goto('/agents?tab=clients')
  await expect(page.getByTestId('agents-clients')).toBeVisible()
  await page.getByTestId('client-new-name').fill('claude-desktop')
  await expect(page.getByTestId('client-register')).toBeDisabled()
  await page.getByTestId('client-new-service-account').fill(accountName)   // the list then shows everyone's, the account's client among them
  await page.getByTestId('client-new-connection').selectOption(first)
  await page.getByTestId('client-register').click()
  const card = page.getByTestId('client-claude-desktop')
  await expect(card).toBeVisible()
  await expect(card.getByTestId('client-connection')).toHaveText(first)

  // the administrator sets the rule of its connection to refuse; it is a stricter rule, so it is saved with no confirmation, and the card lists it
  await card.getByTestId('client-rule-reads-data').selectOption('refuse')
  await expect(card.getByTestId('client-rule-reads-data')).toHaveValue('refuse')
  await expect(card.getByTestId('client-rules').locator('li[data-setting="reads-data: refuse"]').filter({ hasText: `model-provider: ${first}` })).toBeVisible()
  expect(((await (await api.get('/api/agents/policy')).json()).yaml as string)).toContain(first)

  // a token is issued for it and shown once, with the two lines the agent is configured with; before, the line holds a placeholder
  const endpoint = `${new URL(baseURL!).origin}/mcp`
  await expect(page.getByTestId('client-connect')).toContainText(endpoint)
  await expect(page.getByTestId('client-connect')).toContainText('Authorization: Bearer <the token, shown when it is made>')
  await card.getByTestId('client-token-issue').click()
  await expect(page.getByTestId('client-token-secret')).toContainText('ddk_')
  const secret = (await page.getByTestId('client-token-secret').innerText()).trim()
  await expect(page.getByTestId('client-connect')).toHaveText(`${endpoint}\nAuthorization: Bearer ${secret}`)
  await expect(card.getByTestId('client-tokens').locator('tr[data-state="active"]')).toHaveCount(1)

  // the Approvals tab makes no token: the MCP clients tab is the one place
  await page.goto('/agents?tab=inbox')
  await expect(page.getByTestId('agents-inbox')).toBeVisible()
  await expect(page.getByTestId('outside-agents')).toHaveCount(0)
  await expect(page.getByText('Connect an outside agent')).toHaveCount(0)

  // the client's refused call, as the record shows it
  const refusal = `the rule 'reads-data: refuse' of every outside agent on the model provider '${first}', set in agent-policy.yml`
  await page.route('**/api/agents/audit*', (route) => json(route, [{
    id: 'r1', conversationId: null, turn: null, kind: 'tool-refused', person: 'p', personName: 'Client Tester', agent: 'claude-desktop', agentVersion: '1', origin: 'mcp',
    tool: 'data_query_on_gateway', arguments: null, detail: refusal, occurredAt: '2026-12-03T10:00:00Z',
  }]))
  await page.goto('/agents?tab=record')
  await page.getByTestId('record-origin').selectOption('mcp')
  const session = page.getByTestId('record-session').filter({ hasText: 'claude-desktop' })
  await session.getByTestId('record-session-toggle').click()
  const line = session.getByTestId('audit-line').filter({ hasText: 'data_query_on_gateway' })
  await expect(line).toHaveAttribute('data-kind', 'tool-refused')
  await expect(line).toContainText('refused')
  await expect(line).toContainText(refusal)

  // the policy is put back (dropping a refusal loosens it, so it is confirmed) and the connections go, and the client with them: the stories after this one see the console as it was
  expect((await api.put('/api/agents/policy', { data: { yaml: policyBefore, confirmed: true } })).status()).toBe(200)
  for (const name of [first, second]) expect((await api.delete(`/api/outside-connections/${name}`)).status()).toBe(204)
  expect((await (await api.get('/api/agents/clients')).json()) as unknown[]).toHaveLength(0)
})
