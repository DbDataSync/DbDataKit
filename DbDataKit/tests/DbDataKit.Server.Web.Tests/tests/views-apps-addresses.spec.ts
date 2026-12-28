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

// An instance answers at a host name bound to it. The Host names part of the instance editor (the console's Gateway Apps screen, through its relay) binds a name the group's host-name list covers, the apps host routes by `Host`
// from then on (the same listener, no restart), a name the list does not cover is refused in the Gateway's words, and removing the binding stops the routing. The list holds `*.apps.localhost` (`sales.apps.localhost`; the
// requests go to 127.0.0.1 with that Host header, so no DNS is needed). The redirect URIs and the public listener's routing are `HostBindingsManagementTests`, `PublicListenerTests` and `AppAddressingTests`.
// Needs the built Gateway and the console like `gateway-apps-editors.spec.ts`, on ports 8671 (management), 8672 (identity home) and 8673 (apps). It invites a console administrator, so it sorts after `first-run` and
// `identity-home` (`views-` does).

const repoRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../../../..')
const gatewayDll = path.join(repoRoot, 'DbDataGateway/src/DbDataGateway.Server/bin/Debug/net10.0/dbdatakit-gateway.dll')
const gatewayDirectory = path.join(os.tmpdir(), 'dbdatakit-console-e2e-views-apps-addresses')
const managementPort = 8671
const homePort = 8672
const appsPort = 8673
const fallbackWords = 'An app of this DbDataGateway is at'

let gateway: ChildProcess | undefined
let screen: Page

function run(args: string[]): Record<string, any> {
  const text = execFileSync('dotnet', ['exec', gatewayDll, ...args, '--repo', gatewayDirectory, '--format', 'json'], { encoding: 'utf8' })
  return JSON.parse(text).data
}

/** A GET to the apps host as if the person had typed `host`: the request goes to the loopback address with that Host header and name. */
function asked(host: string, requestPath = '/') {
  return new Promise<{ status: number; location?: string; body: string }>((resolve) => {
    https.get({ host: '127.0.0.1', port: appsPort, path: requestPath, headers: { Host: `${host}:${appsPort}` }, servername: host, rejectUnauthorized: false }, (response) => {
      let body = ''
      response.on('data', (chunk) => { body += chunk })
      response.on('end', () => resolve({ status: response.statusCode ?? 0, location: response.headers.location, body }))
    }).on('error', () => resolve({ status: 0, body: '' }))
  })
}

function live(url: string) {
  return new Promise<boolean>((resolve) => {
    https.get(url, { rejectUnauthorized: false }, (response) => { response.resume(); resolve(response.statusCode === 200) }).on('error', () => resolve(false))
  })
}

test.describe.configure({ mode: 'serial' })
test.setTimeout(300_000)

test.beforeAll(async ({ browser, baseURL }) => {
  fs.rmSync(gatewayDirectory, { recursive: true, force: true })
  fs.mkdirSync(path.join(gatewayDirectory, 'config'), { recursive: true })
  const config = path.join(gatewayDirectory, 'config', 'server.yaml')
  fs.writeFileSync(config, [
    'schemaVersion: 2', 'tls: { mode: selfSigned }', 'modules: [apps]', 'definitionPollSeconds: 1',
    `management: { enabled: true, listen: https://127.0.0.1:${managementPort} }`,
    `identity: { listen: https://127.0.0.1:${homePort} }`,
    `apps: { listen: https://127.0.0.1:${appsPort}, home: { clientId: '__CLIENT__' } }`, '',
  ].join('\n'))
  useStateDatabase(config, 'views_apps_addresses_gateway')   // the Gateway's state: a PostgreSQL database of its own (e2e-state.ts)
  const registered = run(['identity', 'client-add', '--name', 'Apps host', '--public', '--redirect', `https://localhost:${appsPort}/apps/-/callback`])
  fs.writeFileSync(config, fs.readFileSync(config, 'utf8').replace('__CLIENT__', registered.client_id))
  const folder = path.join(os.tmpdir(), 'dbdatakit-console-e2e-views-apps-addresses-notes')
  fs.rmSync(folder, { recursive: true, force: true })
  fs.mkdirSync(folder, { recursive: true })
  fs.writeFileSync(path.join(folder, 'app.yaml'), ['schemaVersion: 1', 'name: notes', 'title: Notes', 'version: 1.0.0', 'entry: index.html', 'roles: [viewer]', ''].join('\n'))
  fs.writeFileSync(path.join(folder, 'index.html'), '<!doctype html><html><head><meta charset="utf-8"><title>Notes</title></head><body>notes</body></html>\n')
  run(['apps', 'publish', '--dir', folder])
  run(['apps', 'instance-save', '--name', 'sales', '--app', 'notes'])
  joinAtStart(storiesConsole, 'gateway', gatewayDll, gatewayDirectory, 'Addresses gateway', 'admin,approver')   // it joins the console at its start
  gateway = spawn('dotnet', ['exec', gatewayDll, 'server', 'run', `--Gateway:DataDirectory=${gatewayDirectory}`], { stdio: 'ignore' })
  for (let i = 0; i < 120 && !((await live(`https://localhost:${appsPort}/health/live`)) && (await live(`https://localhost:${homePort}/health/live`))); i++) await new Promise((r) => setTimeout(r, 500))

  const context = await browser.newContext({ baseURL, ignoreHTTPSErrors: true })
  screen = await context.newPage()
  await signInNewAdmin(screen, context, baseURL!, 'Addresses Tester', `views-apps-addresses-${Date.now()}@example.com`)
  await screen.goto('/instances')
  const row = screen.getByTestId('instance-row-Addresses gateway')
  await expect(row.getByTestId('instance-status')).toHaveText('Ready', { timeout: 30_000 })
  await row.getByTestId('instance-open-link').click()
  // the group's host-name list, edited on the server settings screen: localhost and the wildcard whose names serve instances
  await screen.getByTestId('rail-settings').click()
  await expect(screen.getByTestId('host-names-empty')).toBeVisible({ timeout: 20_000 })
  await screen.getByTestId('host-names-add').click()
  await screen.getByTestId('host-name-0-name').fill('localhost')
  await screen.getByTestId('host-names-add').click()
  await screen.getByTestId('host-name-1-name').fill('*.apps.localhost')
  await expect(screen.getByTestId('host-name-1-sign-in')).toBeDisabled()          // a wildcard is never the sign-in host
  await screen.getByTestId('host-names-save').click()
  await expect(screen.getByTestId('host-names-save')).toBeDisabled()               // saved: nothing differs from what the Gateway answered
  await expect(screen.getByTestId('host-name-1-name')).toHaveValue('*.apps.localhost')
  await screen.getByTestId('rail-apps').click()
  await expect(screen.getByTestId('gateway-apps')).toBeVisible()
})

test.afterAll(async () => { await screen?.context().close(); gateway?.kill() })

test('a host name is bound in the instance editor and routes by name, a name the list does not cover is refused in the Gateway\'s words, and removing the binding stops the routing', async () => {
  // before: the name is nobody's, the apps host answers with its own words (and the path form works)
  expect((await asked('sales.apps.localhost')).body).toContain(fallbackWords)
  await expect.poll(async () => (await asked('sales.apps.localhost', '/apps/sales/')).status, { timeout: 20_000 }).not.toBe(404)

  // 1. a name the list does not cover is refused, and nothing is saved
  await expect(screen.getByTestId('instance-row-sales')).toBeVisible({ timeout: 20_000 })
  await screen.getByTestId('instance-edit-sales').click()
  await expect(screen.getByTestId('instance-editor-host-names-none')).toBeVisible({ timeout: 20_000 })
  await screen.getByTestId('instance-editor-host-name-add').click()
  await screen.getByTestId('instance-editor-host-name-input-0').fill('reports.invalid')
  await screen.getByTestId('instance-editor-host-names-save').click()
  await expect(screen.getByTestId('error-banner')).toContainText('reports.invalid is not on the host-name list')
  expect((await asked('reports.invalid')).body).toContain(fallbackWords)

  // 2. a name the wildcard covers: bound, saved, routed by Host at once
  await screen.getByTestId('instance-editor-host-name-input-0').fill('sales.apps.localhost')
  await screen.getByTestId('instance-editor-host-names-save').click()
  await expect(screen.getByTestId('apps-notice')).toContainText('sales answers at sales.apps.localhost')
  await expect.poll(async () => (await asked('sales.apps.localhost')).status, { timeout: 20_000 }).toBe(302)   // the instance's page: no session, so the identity home's sign-in
  expect((await asked('sales.apps.localhost')).body).not.toContain(fallbackWords)
  expect((await asked('other.apps.localhost')).body).toContain(fallbackWords)                                   // a name nobody bound is still nobody's
  await expect(screen.getByTestId('instance-editor-host-names-bound')).toContainText('sales.apps.localhost')

  // 3. removed: the save drops it and the name goes back to nobody's
  await expect(screen.getByTestId('instance-editor-host-name-input-0')).toHaveValue('sales.apps.localhost')
  await screen.getByTestId('instance-editor-host-name-remove-0').click()
  await expect(screen.getByTestId('instance-editor-host-names-none')).toBeVisible()
  await screen.getByTestId('instance-editor-host-names-save').click()
  await expect(screen.getByTestId('apps-notice')).toContainText('sales is bound to no host name now')
  await expect.poll(async () => (await asked('sales.apps.localhost')).body, { timeout: 20_000 }).toContain(fallbackWords)
})
