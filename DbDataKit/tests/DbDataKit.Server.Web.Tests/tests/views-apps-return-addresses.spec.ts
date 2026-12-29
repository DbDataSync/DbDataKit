import { expect, test, type Page } from '@playwright/test'
import { execFileSync, spawn, type ChildProcess } from 'node:child_process'
import fs from 'node:fs'
import https from 'node:https'
import os from 'node:os'
import path from 'node:path'
import { fileURLToPath } from 'node:url'
import { signInNewAdmin } from './people'
import { joinAtStart } from '../e2e-join'
import { useStateDatabase } from '../e2e-state'
import { storiesConsole } from '../playwright.config'

// A Gateway whose apps host signs people in through the identity home of another Gateway (the console's home, the test Gateway) does not learn of that home when a name is bound. The console's Apps screen lists the bound name's
// sign-in return address, warns while the home's client lacks it, and adds it at the home, through the relay. The Gateway's answer and the home's rules are `HostBindingsManagementTests` and `IdentityAdminApiTests`.
// Needs the built Gateway and the console like `views-apps-addresses.spec.ts`, on ports 8731 (management), 8732 (identity home) and 8733 (apps); it sorts after `identity-home`, which needs the console's home to exist first.

const repoRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../../../..')
const gatewayDll = path.join(repoRoot, 'DbDataGateway/src/DbDataGateway.Server/bin/Debug/net10.0/dbdatakit-gateway.dll')
const gatewayDirectory = path.join(os.tmpdir(), 'dbdatakit-console-e2e-views-apps-return-addresses')
const managementPort = 8731
const homePort = 8732
const appsPort = 8733

let gateway: ChildProcess | undefined
let screen: Page
let homeServer = ''
let clientId = ''

function run(args: string[]): Record<string, any> {
  const text = execFileSync('dotnet', ['exec', gatewayDll, ...args, '--repo', gatewayDirectory, '--format', 'json'], { encoding: 'utf8' })
  return JSON.parse(text).data
}

function live(url: string) {
  return new Promise<boolean>((resolve) => {
    https.get(url, { rejectUnauthorized: false }, (response) => { response.resume(); resolve(response.statusCode === 200) }).on('error', () => resolve(false))
  })
}

test.describe.configure({ mode: 'serial' })
test.setTimeout(300_000)

test.beforeAll(async ({ browser, baseURL }) => {
  const context = await browser.newContext({ baseURL, ignoreHTTPSErrors: true })
  screen = await context.newPage()
  await signInNewAdmin(screen, context, baseURL!, 'Return Tester', `views-apps-return-${Date.now()}@example.com`)

  // the console's home, and the client registered there for the second Gateway's apps host
  await expect.poll(async () => (await context.request.get('/api/identity/home')).status(), { timeout: 60_000 }).toBe(200)
  const home = (await (await context.request.get('/api/identity/home')).json()) as { server: string; issuer: string }
  homeServer = home.server
  const made = await context.request.post(`/relay/${encodeURIComponent(home.server)}/api/v1/identity/clients`, {
    data: { name: 'Return addresses apps host', public: true, redirect_uris: [`https://localhost:${appsPort}/apps/-/callback`] },
  })
  expect(made.status(), await made.text()).toBe(200)
  clientId = ((await made.json()) as { id: string }).id

  fs.rmSync(gatewayDirectory, { recursive: true, force: true })
  fs.mkdirSync(path.join(gatewayDirectory, 'config'), { recursive: true })
  const config = path.join(gatewayDirectory, 'config', 'server.yaml')
  fs.writeFileSync(config, [
    'schemaVersion: 2', 'tls: { mode: selfSigned }', 'modules: [apps]', 'definitionPollSeconds: 1',
    `management: { enabled: true, listen: https://127.0.0.1:${managementPort} }`,
    `identity: { listen: https://127.0.0.1:${homePort} }`,
    `apps: { listen: https://127.0.0.1:${appsPort}, home: { authority: '${home.issuer}', clientId: '${clientId}' } }`, '',
  ].join('\n'))
  useStateDatabase(config, 'views_apps_return_addresses_gateway')   // the Gateway's state: a PostgreSQL database of its own (e2e-state.ts)
  const folder = path.join(os.tmpdir(), 'dbdatakit-console-e2e-views-apps-return-addresses-notes')
  fs.rmSync(folder, { recursive: true, force: true })
  fs.mkdirSync(folder, { recursive: true })
  fs.writeFileSync(path.join(folder, 'app.yaml'), ['schemaVersion: 1', 'name: notes', 'title: Notes', 'version: 1.0.0', 'entry: index.html', 'roles: [viewer]', ''].join('\n'))
  fs.writeFileSync(path.join(folder, 'index.html'), '<!doctype html><html><head><meta charset="utf-8"><title>Notes</title></head><body>notes</body></html>\n')
  run(['apps', 'publish', '--dir', folder])
  run(['apps', 'instance-save', '--name', 'sales', '--app', 'notes'])
  joinAtStart(storiesConsole, 'gateway', gatewayDll, gatewayDirectory, 'Return gateway', 'admin,approver')
  gateway = spawn('dotnet', ['exec', gatewayDll, 'server', 'run', `--Gateway:DataDirectory=${gatewayDirectory}`], { stdio: 'ignore' })
  for (let i = 0; i < 120 && !(await live(`https://localhost:${appsPort}/health/live`)); i++) await new Promise((r) => setTimeout(r, 500))

  await screen.goto('/instances')
  const row = screen.getByTestId('instance-row-Return gateway')
  await expect(row.getByTestId('instance-status')).toHaveText('Ready', { timeout: 30_000 })
  await row.getByTestId('instance-open-link').click()
  await screen.getByTestId('rail-settings').click()
  await expect(screen.getByTestId('host-names-empty')).toBeVisible({ timeout: 20_000 })
  await screen.getByTestId('host-names-add').click()
  await screen.getByTestId('host-name-0-name').fill('localhost')
  await screen.getByTestId('host-names-add').click()
  await screen.getByTestId('host-name-1-name').fill('*.apps.localhost')
  await screen.getByTestId('host-names-save').click()
  await expect(screen.getByTestId('host-names-save')).toBeDisabled()
  await screen.getByTestId('rail-apps').click()
  await expect(screen.getByTestId('gateway-apps')).toBeVisible()
})

test.afterAll(async () => { await screen?.context().close(); gateway?.kill() })

test('a bound name\'s return address missing at a home elsewhere is shown until it is added there', async () => {
  await expect(screen.getByTestId('sign-in-addresses')).toHaveCount(0)   // nothing is bound yet
  await expect(screen.getByTestId('instance-row-sales')).toBeVisible({ timeout: 20_000 })
  await screen.getByTestId('instance-edit-sales').click()
  await screen.getByTestId('instance-editor-host-name-add').click()
  await screen.getByTestId('instance-editor-host-name-input-0').fill('sales.apps.localhost')
  await screen.getByTestId('instance-editor-host-names-save').click()
  await expect(screen.getByTestId('apps-notice')).toContainText('sales answers at sales.apps.localhost')

  const address = screen.getByTestId('sign-in-address-sales.apps.localhost')
  await expect(address.getByTestId('sign-in-address-url')).toContainText('https://sales.apps.localhost', { timeout: 20_000 })
  await expect(address.getByTestId('sign-in-address-state')).toHaveText('missing', { timeout: 20_000 })
  await expect(screen.getByTestId('sign-in-addresses-missing')).toBeVisible()
  const url = (await address.getByTestId('sign-in-address-url').textContent())!

  await screen.getByTestId('sign-in-addresses-add').click()
  await expect(address.getByTestId('sign-in-address-state')).toHaveText('registered', { timeout: 20_000 })
  await expect(screen.getByTestId('sign-in-addresses-missing')).toHaveCount(0)
  const listed = await screen.context().request.get(`/relay/${encodeURIComponent(homeServer)}/api/v1/identity/clients`)
  const client = ((await listed.json()) as { clients: { id: string; redirect_uris: string[] }[] }).clients.find((c) => c.id === clientId)!
  expect(client.redirect_uris).toContain(url)
})
