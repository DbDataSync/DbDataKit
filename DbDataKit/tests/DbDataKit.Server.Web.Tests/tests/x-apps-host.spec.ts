import { expect, test, type BrowserContext, type Page } from '@playwright/test'
import { execFileSync, spawn, type ChildProcess } from 'node:child_process'
import fs from 'node:fs'
import http from 'node:http'
import https from 'node:https'
import os from 'node:os'
import path from 'node:path'
import { fileURLToPath } from 'node:url'
import pg from 'pg'
import { joinAtStart, joinedServer } from '../e2e-join'
import { useStateDatabase } from '../e2e-state'
import { storiesConsole } from '../playwright.config'
import { publishEntityModel } from './entity-model-publish'
import { signInNewAdmin } from './people'

// Plan 26, AP05, and plan 20 O08c: a sandboxed code app in a real browser. A person signs in at the identity home, opens the app on the apps host, and the app (a document with an opaque origin) reads and writes rows of a
// master data model through the host: the shell hands it a token, the host checks it and answers from the model the Store published to the group, within the scope of the app's manifest. The app cannot read the host's
// page or its cookies. The Gateway (modules `identity` and `apps`, with its management API) is started here and joins the test console; the Store's command line makes the model's tables and an administrator publishes
// the model to the Gateway through the console. Needs a PostgreSQL (`DBDATAKIT_TEST_E2E_PG`, an Npgsql connection string) for the model's tables. It invites a console administrator, so its name sorts after identity-home.

const __dirname = path.dirname(fileURLToPath(import.meta.url))
const repoRoot = path.resolve(__dirname, '../../../..')
const gatewayDll = path.join(repoRoot, 'DbDataGateway/src/DbDataGateway.Server/bin/Debug/net10.0/dbdatakit-gateway.dll')
const storeDll = path.join(repoRoot, 'DbDataStore/src/DbDataStore.Server/bin/Debug/net10.0/dbdatastore.dll')
const warehouse = process.env.DBDATAKIT_TEST_E2E_PG

const gatewayDirectory = path.join(os.tmpdir(), 'dbdatakit-e2e-apps-gateway')
const storeDirectory = path.join(os.tmpdir(), 'dbdatakit-e2e-apps-store')
const appDirectory = path.join(os.tmpdir(), 'dbdatakit-e2e-apps-app')
const appsPort = 8512
const managementPort = 8513
const homeUrl = `https://localhost:${appsPort}/-/identity`   // the identity home, under /-/ on the Gateway's public listener
const appsUrl = `https://localhost:${appsPort}`
const connectionVariable = 'DBDATAKIT_E2E_APPS_MDM'
const gatewayName = 'Apps host gateway'

const running: ChildProcess[] = []

function start(args: string[], env: Record<string, string> = {}) {
  const child = spawn('dotnet', ['exec', ...args], { env: { ...process.env, ...env }, stdio: ['ignore', 'pipe', 'pipe'] })
  let output = ''
  child.stdout!.on('data', (chunk) => { output += chunk })
  child.stderr!.on('data', (chunk) => { output += chunk })
  running.push(child)
  return { child, output: () => output }
}

function answers(url: string) {
  return new Promise<boolean>((resolve) => {
    https.get(url, { rejectUnauthorized: false }, (response) => { response.resume(); resolve(response.statusCode === 200) }).on('error', () => resolve(false))
  })
}

async function waitFor(url: string, what: () => string) {
  for (let i = 0; i < 120; i++) {
    if (await answers(url)) return
    await new Promise((resolve) => setTimeout(resolve, 500))
  }
  throw new Error(`${url} did not answer. Output:\n${what()}`)
}

/** A command of a product's command line on its directory, as an operator runs it; the JSON document's data. */
function run(dll: string, directory: string, args: string[], env: Record<string, string> = {}): Record<string, any> {
  const text = execFileSync('dotnet', ['exec', dll, ...args, '--repo', directory, '--format', 'json'], { encoding: 'utf8', env: { ...process.env, ...env } })
  return JSON.parse(text).data
}

async function addAuthenticator(context: BrowserContext, page: Page) {
  const cdp = await context.newCDPSession(page)
  await cdp.send('WebAuthn.enable')
  await cdp.send('WebAuthn.addVirtualAuthenticator', {
    options: { protocol: 'ctap2', transport: 'internal', hasResidentKey: true, hasUserVerification: true, isUserVerified: true, automaticPresenceSimulation: true },
  })
}

// the origin of an organisation's portal: it may frame `acme`; another origin may not
const portalOrigin = 'http://localhost:8514'
const otherOrigin = 'http://localhost:8515'

// two portals that mount the same instances and look different (declared: data the shell renders, no script)
const portalYaml = (name: string, title: string, accent: string, menu: string, footer: boolean, mounts: string) => [
  'schemaVersion: 1', `name: ${name}`, `title: ${title}`, 'version: 1.0.0', 'kind: portal', 'portal:',
  `  identity: {title: ${title}, footer: "${title} footer"}`, `  theme: {light: {sui-accent: "${accent}"}}`, `  layout: {menu: ${menu}, footer: ${footer}, header: [person]}`,
  mounts, '',
].join('\n')

// AP16: a trusted portal. Its document runs on the host's origin (no sandbox): it asks the host for its own token with the person's session and writes a row, which the Store's audit names with the approval.
const trustedYaml = [
  'schemaVersion: 1', 'name: portal-trusted', 'title: Trusted portal', 'version: 1.0.0', 'kind: portal', 'entry: index.html', 'trust: trusted', 'roles: [author]',
  'models:', '  - model: territories', '    entities: {territory: [read, write]}', 'portal:', '  mounts: [{app: acme, path: /sales/}]', '',
].join('\n')
const trustedIndex = '<!doctype html><html><head><meta charset="utf-8"><title>Trusted portal</title></head><body><h1>Trusted portal</h1><pre id="portal-out">loading</pre><script src="portal.js"></script></body></html>\n'
const trustedScript = `
const out = (text) => { document.getElementById('portal-out').textContent = text }
async function main() {
  const t = await fetch('/-/apps/trusted/api/v1/token', { method: 'POST', credentials: 'same-origin', headers: { 'X-DbData-Shell': '1' } })
  if (!t.ok) throw new Error('token ' + t.status)
  const headers = { Authorization: 'Bearer ' + (await t.json()).token, 'Content-Type': 'application/json' }
  const write = await fetch('/-/apps/trusted/api/v1/data/models/territories/changes', { method: 'POST', headers, body: JSON.stringify({ changes: [{ action: 'insert', entity: 'territory', values: { code: 'PT', name: 'Portal Row', quota: 1 } }] }) })
  out('origin ' + location.origin + '; write ' + write.status)
}
main().catch((e) => out('failed: ' + e.message))
`

const manifest = [
  'schemaVersion: 1', 'name: territory-notes', 'title: Territory notes', 'version: 1.0.0', 'entry: index.html', 'roles: [author]',
  'storage: {user: true, instance: true, quota_mb: 5}', 'models:', '  - model: territories', '    entities: {territory: [read, write]}', '',
].join('\n')

// The app: a page and a script (the policy allows no inline script). It asks the shell for a token, writes a row and reads the rows back through the host, and tries to reach what a sandbox must not.
const index = '<!doctype html><html><head><meta charset="utf-8"><title>Territory notes</title></head><body><h1>Territory notes</h1>' +
  '<button id="go">go</button><pre id="route">none</pre><pre id="theme">none</pre><pre id="storage">loading</pre><pre id="rows">loading</pre><pre id="parent-cookie">untested</pre><pre id="own-cookie">untested</pre><pre id="elsewhere">untested</pre><script src="app.js"></script></body></html>\n'
const script = `
const out = (id, text) => { document.getElementById(id).textContent = text }
const waiting = new Map()
window.addEventListener('message', (event) => {
  const m = event.data
  if (event.source !== window.parent || !m || m.dbdata !== 'app/1') return
  if (m.type === 'navigate') { out('route', m.path); return }
  if (m.type === 'theme') { out('theme', (m.tokens.light || {})['sui-accent'] || 'none'); return }
  if (!waiting.has(m.id)) return
  waiting.get(m.id)(m); waiting.delete(m.id)
})
const token = () => new Promise((resolve, reject) => {
  const id = String(Math.random())
  waiting.set(id, (m) => (m.type === 'token' ? resolve(m.token) : reject(new Error(m.message))))
  window.parent.postMessage({ dbdata: 'app/1', type: 'token.request', id }, '*')
})
document.getElementById('go').onclick = () => {
  window.parent.postMessage({ dbdata: 'app/1', type: 'route', path: '/territories/NA' }, '*')
  out('route', '/territories/NA')
}
// app storage goes through the shell too: a sandboxed document has no localStorage
const store = (body) => new Promise((resolve, reject) => {
  const id = String(Math.random())
  waiting.set(id, (m) => (m.type === 'storage.result' ? resolve(m.result) : reject(new Error(m.message))))
  window.parent.postMessage({ dbdata: 'app/1', type: 'storage', id, ...body }, '*')
})
async function storage() {
  try { localStorage.setItem('k', 'v'); out('storage', 'localStorage works') } catch (e) { /* expected: opaque origin */ }
  await store({ op: 'set', scope: 'user', key: 'theme', value: 'dark' })
  await store({ op: 'set', scope: 'instance', key: 'motd', value: { text: 'hi' } })
  const theme = await store({ op: 'get', scope: 'user', key: 'theme' })
  const motd = await store({ op: 'get', scope: 'instance', key: 'motd' })
  const big = await store({ op: 'set', scope: 'user', key: 'big', value: 'x'.repeat(300 * 1024) }).then(() => 'stored', (e) => 'refused')
  out('storage', 'theme ' + theme.value + '; motd ' + motd.value.text + '; big ' + big)
}
storage().catch((e) => out('storage', 'failed: ' + e.message))
const data = '/-/apps/acme/api/v1/data/models/territories'
async function main() {
  const t = await token()
  const headers = { Authorization: 'Bearer ' + t, 'Content-Type': 'application/json' }
  const write = await fetch(data + '/changes', { method: 'POST', headers, body: JSON.stringify({ changes: [{ action: 'insert', entity: 'territory', values: { code: 'NA', name: 'North America', quota: 10 } }] }) })
  const rows = await (await fetch(data + '/entities/territory/rows', { headers })).json()
  out('rows', 'write ' + write.status + '; rows ' + rows.rows.map((r) => r.values.name).join(','))
  // another entity of the same model is outside the manifest's scope
  const other = await fetch(data + '/entities/region/rows', { headers })
  out('rows', document.getElementById('rows').textContent + '; region ' + other.status)
}
main().catch((e) => out('rows', 'failed: ' + e.message))
try { out('parent-cookie', 'read ' + window.parent.document.cookie) } catch (e) { out('parent-cookie', 'blocked ' + e.name) }
try { out('own-cookie', 'read ' + document.cookie) } catch (e) { out('own-cookie', 'blocked ' + e.name) }
fetch('https://example.com/', { mode: 'no-cors' }).then(() => out('elsewhere', 'reached'), () => out('elsewhere', 'blocked'))
`

test.describe.configure({ mode: 'serial' })

test.beforeAll(async ({ browser, baseURL }) => {
  test.skip(!warehouse, 'set DBDATAKIT_TEST_E2E_PG to run the apps host story')
  for (const directory of [gatewayDirectory, storeDirectory, appDirectory]) {
    fs.rmSync(directory, { recursive: true, force: true })
    fs.mkdirSync(directory, { recursive: true })
  }

  // the Store: a model on the PostgreSQL, published to the Gateway's group below
  const client = new pg.Client({ connectionString: toPg(warehouse!) })
  await client.connect()
  await client.query('DROP SCHEMA IF EXISTS territories CASCADE')
  await client.end()
  fs.mkdirSync(path.join(storeDirectory, 'connections'), { recursive: true })
  fs.writeFileSync(path.join(storeDirectory, 'connections', 'mdm.yaml'), `schema: connection/1\nname: mdm\nengine: postgres\nconnection_string_secret: 'env:${connectionVariable}'\ntls:\n  encrypt: false\n`)
  const modelFile = path.join(storeDirectory, 'territories.yaml')
  fs.writeFileSync(modelFile, [
    'schemaVersion: 1', 'name: territories', 'storage: {connection: mdm}', 'entities:', '  territory:', '    key: [code]', '    attributes:',
    '      code: {type: VARCHAR(10), required: true}', '      name: {type: VARCHAR(100), required: true}', '      quota: {type: "DECIMAL(10,2)", min: 0}', '',
  ].join('\n'))
  const env = { [connectionVariable]: warehouse! }
  run(storeDll, storeDirectory, ['model', 'put', '--file', modelFile])
  run(storeDll, storeDirectory, ['storage', 'create', '--model', 'territories'], env)

  // the Gateway: the identity home and the apps host, with the apps host's client registered at the home before it starts
  fs.mkdirSync(path.join(gatewayDirectory, 'config'), { recursive: true })
  fs.writeFileSync(path.join(gatewayDirectory, 'config', 'server.yaml'), [
    'schemaVersion: 2', 'tls: { mode: selfSigned }', 'modules: [apps]', 'definitionPollSeconds: 1',
    `management: { enabled: true, listen: https://127.0.0.1:${managementPort} }`,
    `public: { listen: https://127.0.0.1:${appsPort} }`, `apps: { home: { clientId: '__CLIENT__' } }`, '',
  ].join('\n'))
  useStateDatabase(path.join(gatewayDirectory, 'config', 'server.yaml'), 'apps_host_gateway')   // the Gateway's state: a PostgreSQL database of its own (e2e-state.ts)
  const registered = run(gatewayDll, gatewayDirectory, ['identity', 'client-add', '--name', 'Apps host', '--public', '--redirect', `${appsUrl}/-/apps/-/callback`])
  const file = path.join(gatewayDirectory, 'config', 'server.yaml')
  fs.writeFileSync(file, fs.readFileSync(file, 'utf8').replace('__CLIENT__', registered.client_id))

  // the app, published and served as the instance `acme`, whose data is the Store's default copy of the model
  fs.writeFileSync(path.join(appDirectory, 'app.yaml'), manifest)
  fs.writeFileSync(path.join(appDirectory, 'index.html'), index)
  fs.writeFileSync(path.join(appDirectory, 'app.js'), script)
  run(gatewayDll, gatewayDirectory, ['apps', 'publish', '--dir', appDirectory])
  run(gatewayDll, gatewayDirectory, ['apps', 'instance-save', '--name', 'acme', '--app', 'territory-notes', '--bind', 'territories=default', '--setting', `embed.allowed_origins=${portalOrigin}`])
  // two portals over the same instances; `hidden` is mounted in the first and Ada has no role on it
  for (const [name, text] of [
    ['portal-alpha', portalYaml('portal-alpha', 'Alpha Co', '#ff0000', 'side', true, '  mounts: [{app: acme, path: /sales/}, {app: beta, path: /beta/}, {app: hidden, path: /hidden/}]\n  navigation: [{app: acme, label: Sales}, {app: beta, label: Beta}, {app: hidden, label: Hidden}]\n  slots: {aside: beta}')],
    ['portal-omega', portalYaml('portal-omega', 'Omega Ltd', '#0000ff', 'top', false, '  mounts: [{app: acme, path: /work/}]\n  navigation: [{app: acme, label: Work}]')],
  ]) {
    const directory = path.join(os.tmpdir(), `dbdata-e2e-${name}`)
    fs.rmSync(directory, { recursive: true, force: true })
    fs.mkdirSync(directory, { recursive: true })
    fs.writeFileSync(path.join(directory, 'app.yaml'), text)
    run(gatewayDll, gatewayDirectory, ['apps', 'publish', '--dir', directory])
    run(gatewayDll, gatewayDirectory, ['apps', 'instance-save', '--name', name.replace('portal-', ''), '--app', name])
  }
  // two more instances and a menu of three: Ada is given a role on beta but not on hidden
  for (const name of ['beta', 'hidden']) run(gatewayDll, gatewayDirectory, ['apps', 'instance-save', '--name', name, '--app', 'territory-notes', '--bind', 'territories=default'])
  run(gatewayDll, gatewayDirectory, ['apps', 'nav-save', '--name', 'main', '--title', 'Main', '--item', 'acme=Acme,beta=Beta,hidden=Hidden'])
  joinAtStart(storiesConsole, 'gateway', gatewayDll, gatewayDirectory, gatewayName, 'admin')   // it joins the console at its start
  const gateway = start([gatewayDll, 'server', 'run', `--Gateway:DataDirectory=${gatewayDirectory}`])
  await waitFor(`${homeUrl}/.well-known/openid-configuration`, gateway.output)
  await waitFor(`${appsUrl}/-/apps/-/shell.js`, gateway.output)

  // an administrator publishes the model to the Gateway through the console: the login, the data source and the model, which every instance of the group serves from then on. The publish went through this
  // instance's management API, and the instance that answers a publish serves what it published before it answers: nothing to wait for
  const context = await browser.newContext({ baseURL, ignoreHTTPSErrors: true })
  await signInNewAdmin(await context.newPage(), context, baseURL!, 'Apps Publisher', `apps-host-${Date.now()}@example.com`)
  await publishEntityModel(context.request, await joinedServer(context.request, gatewayName), { name: 'territories', text: fs.readFileSync(modelFile, 'utf8'), connection: 'mdm', engine: 'postgres', login: warehouse! })
  await context.close()
})

test.afterAll(async () => {
  for (const child of running) child.kill()
})

/** The Npgsql connection string of the CI as a node-postgres one. */
function toPg(npgsql: string) {
  const parts = Object.fromEntries(npgsql.split(';').filter(Boolean).map((p) => p.split('=') as [string, string]))
  return `postgres://${parts.Username}:${parts.Password}@${parts.Host}:${parts.Port ?? 5432}/${parts.Database}`
}

test('a person signs in and the sandboxed app reads and writes the published model through the host, and reaches nothing else', async ({ page, context }) => {
  await addAuthenticator(context, page)

  // Ada enrols at the home with an invitation, and is given a role on the app
  const invitation = run(gatewayDll, gatewayDirectory, ['identity', 'invite', '--email', 'ada@example.com', '--url', homeUrl])
  await page.goto(invitation.url)
  await page.getByTestId('identity-invite-name').fill('Ada Lovelace')
  await page.getByTestId('identity-invite-enrol').click()
  await expect(page.getByTestId('identity-invite-done')).toHaveText('Signed in as Ada Lovelace.')

  // without a role on the app the host refuses her
  await page.goto(`${appsUrl}/-/apps/acme/`)
  await expect(page.locator('body')).toContainText('gives you no role on this app')

  const ada = run(gatewayDll, gatewayDirectory, ['identity', 'user-list']).users.find((u: any) => u.name === 'Ada Lovelace')
  run(gatewayDll, gatewayDirectory, ['identity', 'assign', '--user', ada.id, '--app', 'acme', '--roles', 'author'])
  run(gatewayDll, gatewayDirectory, ['identity', 'assign', '--user', ada.id, '--app', 'beta', '--roles', 'author'])

  // a new sign-in at the apps host (the host reads her roles when she arrives); the home already knows her
  await context.clearCookies({ domain: 'localhost' })
  await page.goto(`${homeUrl}/sign-in`)
  await page.getByTestId('identity-sign-in-passkey').click()
  await expect(page.getByTestId('identity-signed-in')).toHaveText('Signed in as Ada Lovelace.')
  await page.goto(`${appsUrl}/-/apps/acme/`)

  // the shell frames the app with the sandbox attribute and no allow-same-origin
  const frameElement = page.locator('#app-frame')
  await expect(frameElement).toHaveAttribute('sandbox', 'allow-scripts allow-forms allow-popups')
  const app = page.frameLocator('#app-frame')

  // the app wrote a row and read it back through the host, and its scope stops at the entity the manifest names
  await expect(app.locator('#rows')).toHaveText('write 200; rows North America; region 403')

  // it cannot read the host's page or cookies, has no cookies of its own to read, and cannot reach another host
  await expect(app.locator('#parent-cookie')).toHaveText(/^blocked /)
  await expect(app.locator('#own-cookie')).toHaveText(/^blocked /)
  await expect(app.locator('#elsewhere')).toHaveText('blocked')

  // storage through the shell: a user value and an instance value read back, and a value over the limit is refused
  await expect(app.locator('#storage')).toHaveText('theme dark; motd hi; big refused')

  // the shell's header is the host's: the person, and the menu with only the instances she may open
  await expect(page.locator('header .who')).toHaveText('Ada Lovelace')
  await expect(page.locator('header nav a')).toHaveText(['Acme', 'Beta'])
  await expect(page.locator('header nav a[aria-current=page]')).toHaveText('Acme')

  // the app reports a route and the address follows; the menu leads to another instance and the back button returns to the route
  await app.locator('#go').click()
  await expect(page).toHaveURL(`${appsUrl}/-/apps/acme/?launch#/territories/NA`)   // the sign-in returned to the launch address
  await page.locator('header nav a', { hasText: 'Beta' }).click()
  await expect(page).toHaveURL(`${appsUrl}/-/apps/beta/`)
  await page.goBack()
  await expect(page).toHaveURL(`${appsUrl}/-/apps/acme/?launch#/territories/NA`)
  await expect(page.frameLocator('#app-frame').locator('#route')).toHaveText('/territories/NA')

  // a pasted link opens the app at that route
  await page.goto(`${appsUrl}/-/apps/beta/`)
  await page.goto(`${appsUrl}/-/apps/acme/#/territories/NA`)
  await expect(page.frameLocator('#app-frame').locator('#route')).toHaveText('/territories/NA')

  // the catalog lists the instances she may open (not `hidden`), each with the address that launches it
  const catalog = await page.evaluate(async () => (await fetch('/-/apps/-/api/v1/catalog')).json())
  expect(catalog.instances.map((i: any) => i.name).sort()).toEqual(['acme', 'beta'])
  expect(catalog.instances.find((i: any) => i.name === 'acme').launch).toBe('/-/apps/acme/?launch')

  // the portal's page may frame an instance (and sees no header with ?embed); a page on another origin is refused by the browser
  // (two small servers stand in for the portals; a page Playwright fulfils itself is not "local" to Chromium and would be blocked from a localhost frame)
  const portals = [portalOrigin, otherOrigin].map((origin) => {
    const server = http.createServer((_, res) => { res.setHeader('Content-Type', 'text/html'); res.end(`<iframe id="f" src="${appsUrl}/-/apps/acme/?embed"></iframe>`) })
    server.listen(Number(new URL(origin).port))
    return server
  })
  const framed = await context.newPage()
  await framed.goto(`${portalOrigin}/portal`)
  await expect.poll(() => framed.frames().map((f) => f.url()).join(' | ')).toContain(`${appsUrl}/-/apps/acme/`)
  const inner = framed.frames().find((f) => f.url().startsWith(appsUrl))!
  await expect(inner.locator('#app-frame')).toHaveAttribute('sandbox', /allow-scripts/)
  await expect(inner.locator('header')).toHaveCount(0)
  const refused = await context.newPage()
  await refused.goto(`${otherOrigin}/portal`)
  // a frame the browser refuses has no address (an empty one in this Chromium, `chrome-error:` in others), never the app's
  await expect.poll(() => refused.frames().filter((f) => f !== refused.mainFrame()).some((f) => f.url() === '' || f.url().startsWith('chrome-error:'))).toBe(true)
  expect(refused.frames().some((f) => f.url().startsWith(appsUrl))).toBe(false)
  for (const server of portals) server.close()

  // a portal draws the same app its own way: its identity, its menu (without `hidden`), the theme handed to the app's frame
  await page.goto(`${appsUrl}/-/apps/alpha/`)
  await expect(page.locator('.portal-title')).toHaveText('Alpha Co')
  await expect(page.locator('nav.portal.side a')).toHaveText(['Sales', 'Beta'])
  await expect(page.locator('footer.portal')).toContainText('Alpha Co footer')
  // the home lists the mounted instances Ada may open: not `hidden`
  await expect(page.locator('ul.tiles li a')).toHaveText(['Territory notes', 'Territory notes'])
  await expect(page.locator('ul.tiles li a').first()).toHaveAttribute('href', '/-/apps/alpha/sales/')
  // an app in the aside slot is a sandboxed frame of its own, themed like the page
  await expect(page.locator('iframe.slot-aside')).toHaveAttribute('sandbox', 'allow-scripts allow-forms allow-popups')
  await expect(page.frameLocator('iframe.slot-aside').locator('#theme')).toHaveText('#ff0000')
  await page.locator('nav.portal a', { hasText: 'Sales' }).click()
  await expect(page).toHaveURL(`${appsUrl}/-/apps/alpha/sales/`)
  await expect(page.locator('nav.portal a[aria-current=page]')).toHaveText('Sales')
  await expect(page.frameLocator('#app-frame').locator('#theme')).toHaveText('#ff0000')
  expect((await page.goto(`${appsUrl}/-/apps/alpha/hidden/`))!.status()).toBe(403)

  // the about page lists the manifest's data access, and asks for no consent
  await page.goto(`${appsUrl}/-/apps/acme/about`)
  await expect(page.locator('ul.access li')).toHaveText(['territories.territory: read and write'])
  await expect(page.locator('dl.about')).toContainText('sandboxed')

  await page.goto(`${appsUrl}/-/apps/omega/work/`)
  await expect(page.locator('.portal-title')).toHaveText('Omega Ltd')
  await expect(page.locator('nav.portal.side')).toHaveCount(0)
  await expect(page.locator('footer.portal')).toHaveCount(0)
  await expect(page.frameLocator('#app-frame').locator('#theme')).toHaveText('#0000ff')
  await expect(page.frameLocator('#app-frame').locator('#rows')).toContainText('rows North America')   // (the insert is refused the second time: the row exists)

  // the row is in the model's tables
  const client = new pg.Client({ connectionString: toPg(warehouse!) })
  await client.connect()
  const rows = await client.query('SELECT name FROM territories.territory')
  await client.end()
  expect(rows.rows.map((r) => r.name)).toEqual(['North America'])

  // a portal with code of its own (trusted), made here because the first-run invitation exists only while the home has no user (a service account is one): published with an approval that is revoked again, and run only once
  // someone other than its author approves that version
  const trustedDirectory = path.join(os.tmpdir(), 'dbdata-e2e-portal-trusted')
  fs.rmSync(trustedDirectory, { recursive: true, force: true })
  fs.mkdirSync(trustedDirectory, { recursive: true })
  fs.writeFileSync(path.join(trustedDirectory, 'app.yaml'), trustedYaml)
  fs.writeFileSync(path.join(trustedDirectory, 'index.html'), trustedIndex)
  fs.writeFileSync(path.join(trustedDirectory, 'portal.js'), trustedScript)
  // AP15: publishing a trusted portal needs an approval for these exact files, by a user of the identity home who holds the Approver role on the server (a service account is a home user): grace is made
  // one, approves the files before the publish and revokes at once, so the portal is published and not run until the story approves that version (AP16)
  expect(() => run(gatewayDll, gatewayDirectory, ['apps', 'publish', '--dir', trustedDirectory])).toThrow()   // refused: no approval yet
  expect(() => run(gatewayDll, gatewayDirectory, ['apps', 'approve', '--path', trustedDirectory, '--by', 'grace'])).toThrow()   // refused: grace is no one yet (the attempt makes the server's own id, which the role names)
  const serverId = /instanceId: (\S+)/.exec(fs.readFileSync(path.join(gatewayDirectory, 'config', 'server.yaml'), 'utf8'))![1]
  const graceAccount = run(gatewayDll, gatewayDirectory, ['identity', 'service-account-add', '--name', 'grace'])
  run(gatewayDll, gatewayDirectory, ['identity', 'assign', '--user', graceAccount.id, '--server', serverId, '--roles', 'approver'])
  const first = run(gatewayDll, gatewayDirectory, ['apps', 'approve', '--path', trustedDirectory, '--by', 'grace', '--note', 'so that it can be published'])
  run(gatewayDll, gatewayDirectory, ['apps', 'publish', '--dir', trustedDirectory])
  run(gatewayDll, gatewayDirectory, ['apps', 'approval-revoke', '--id', first.id, '--by', 'grace'])
  run(gatewayDll, gatewayDirectory, ['apps', 'instance-save', '--name', 'trusted', '--app', 'portal-trusted'])
  // AP16: the trusted portal is not run without an approval: the person gets the default portal, and the reason. The command wrote the instance to the group's
  // definitions, which the host reads every second, so the page is opened again until the host serves it
  await expect(async () => {
    await page.goto(`${appsUrl}/-/apps/trusted/`)
    await expect(page.locator('p.notice')).toContainText('Showing the default portal instead.', { timeout: 5_000 })
  }).toPass({ timeout: 60_000 })
  await expect(page.locator('p.notice')).toContainText('asks to be trusted')
  await expect(page.locator('#portal-out')).toHaveCount(0)
  expect((await page.goto(`${appsUrl}/-/apps/trusted/_app/`))!.status()).toBe(403)

  // an approval by someone else (not its author) for that exact version; Ada is given a role on the portal and signs in again
  const approval = run(gatewayDll, gatewayDirectory, ['apps', 'approve', '--app', 'portal-trusted', '--version', '1', '--by', 'grace', '--note', 'reviewed'])
  const user = run(gatewayDll, gatewayDirectory, ['identity', 'user-list']).users.find((u: any) => u.name === 'Ada Lovelace')
  run(gatewayDll, gatewayDirectory, ['identity', 'assign', '--user', user.id, '--app', 'trusted', '--roles', 'author'])
  await context.clearCookies({ domain: 'localhost' })
  await page.goto(`${homeUrl}/sign-in`)
  await page.getByTestId('identity-sign-in-passkey').click()
  await expect(page.getByTestId('identity-signed-in')).toHaveText('Signed in as Ada Lovelace.')

  // approved: its own page on the host's origin, which calls the data API for Ada through its own token
  await page.goto(`${appsUrl}/-/apps/trusted/`)
  await expect(page.locator('#portal-out')).toHaveText(`origin ${appsUrl}; write 200`)
  await expect(page.locator('p.notice')).toHaveCount(0)

  // and the Store's audit row of that write names her, the portal's version and the approver
  const audited = new pg.Client({ connectionString: toPg(warehouse!) })
  await audited.connect()
  const trail = await audited.query("SELECT actor_name FROM territories._audit WHERE row_key LIKE '%PT%'")
  await audited.end()
  expect(trail.rows.map((r) => r.actor_name)).toEqual([`Ada Lovelace, through portal-trusted 1.0.0, approved by grace (${approval.id})`])

  // revoked: the portal is not run again
  run(gatewayDll, gatewayDirectory, ['apps', 'approval-revoke', '--id', approval.id, '--by', 'grace'])
  await page.goto(`${appsUrl}/-/apps/trusted/`)
  await expect(page.locator('p.notice')).toContainText('Showing the default portal instead.')
  await expect(page.locator('#portal-out')).toHaveCount(0)

  // AP20: the rest of the lifecycle at the command line. An update is a new version the unpinned instance follows, a rollback returns to the one before, and a removed instance answers 404 (the hosts read the group's definitions every second)
  const versionsOf = () => run(gatewayDll, gatewayDirectory, ['apps', 'list']).apps.find((a: any) => a.name === 'territory-notes').versions
  expect(versionsOf()).toEqual([1])
  fs.writeFileSync(path.join(appDirectory, 'index.html'), index.replace('<button id="go">go</button>', '<button id="go">go</button><pre id="build">second build</pre>'))
  expect(run(gatewayDll, gatewayDirectory, ['apps', 'publish', '--dir', appDirectory, '--note', 'second build']).version).toBe(2)
  expect(versionsOf()).toEqual([1, 2])
  await expect(async () => {
    await page.goto(`${appsUrl}/-/apps/acme/`)
    await expect(page.frameLocator('#app-frame').locator('#build')).toHaveText('second build', { timeout: 1000 })
  }).toPass()
  expect(run(gatewayDll, gatewayDirectory, ['apps', 'rollback', '--app', 'territory-notes']).version).toBe(1)
  await expect(async () => {
    await page.goto(`${appsUrl}/-/apps/acme/`)
    await expect(page.frameLocator('#app-frame').locator('#rows')).toHaveText(/rows /, { timeout: 1000 })
    await expect(page.frameLocator('#app-frame').locator('#build')).toHaveCount(0, { timeout: 1000 })
  }).toPass()
  // an instance a portal mounts cannot be removed; one nobody mounts can, and then its address is gone (Ada has no role on it: 403 before, 404 after)
  expect(() => run(gatewayDll, gatewayDirectory, ['apps', 'instance-remove', '--name', 'acme'])).toThrow()
  run(gatewayDll, gatewayDirectory, ['apps', 'instance-save', '--name', 'scratch', '--app', 'territory-notes', '--bind', 'territories=default'])
  await expect(async () => { expect((await page.goto(`${appsUrl}/-/apps/scratch/`))!.status()).toBe(403) }).toPass()
  run(gatewayDll, gatewayDirectory, ['apps', 'instance-remove', '--name', 'scratch'])
  await expect(async () => { expect((await page.goto(`${appsUrl}/-/apps/scratch/`))!.status()).toBe(404) }).toPass()
})
