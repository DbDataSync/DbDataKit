import { expect, test } from '@playwright/test'
import { spawn, type ChildProcess } from 'node:child_process'
import { generateKeyPairSync, sign } from 'node:crypto'
import fs from 'node:fs'
import http from 'node:http'
import https from 'node:https'
import type { AddressInfo } from 'node:net'
import os from 'node:os'
import path from 'node:path'
import { fileURLToPath } from 'node:url'
import { joinAtStart, joinedServer } from '../e2e-join'
import { useStateDatabase } from '../e2e-state'
import { scratchDirectory, storiesConsole } from '../playwright.config'
import { signInNewAdmin } from './people'

// An administrator turns on the identity home's sign-ins from outside on the Gateway's Identity home page: Windows, and Entra ID with its app's secret in a
// vault. After a restart the home offers both, and a person signs in through a stand-in tenant, which only takes the secret the stand-in vault holds.
//
// Ports (a port table: 8671 the public listener with the identity home under `/-/`, 8672 the management API, 8673 Flight SQL; the tenant and the vault take
// free ones). The story starts its own Gateway, so the config has no webServer for it; it invites a console administrator, so its name sorts after identity-home.

const __dirname = path.dirname(fileURLToPath(import.meta.url))
const repoRoot = path.resolve(__dirname, '../../../..')
const gatewayDll = process.env.DBDATAKIT_TEST_E2E_GATEWAY_DLL ?? path.join(repoRoot, 'DbDataGateway/src/DbDataGateway.Server/bin/Debug/net10.0/dbdatakit-gateway.dll')

const root = path.join(os.tmpdir(), 'dbdatakit-e2e-gateway-signin')
const gatewayDirectory = path.join(root, 'gateway')
const homeUrl = 'https://localhost:8671/-/identity'
const managementPort = 8672
const flightPort = 8673
const gatewayName = 'Sign-in gateway'
const clientSecret = 'e2e-tenant-secret'

let gateway: { child: ChildProcess; output: () => string } | undefined
const stubs: http.Server[] = []

function answers(url: string) {
  return new Promise<boolean>((resolve) => {
    https.get(url, { rejectUnauthorized: false }, (response) => { response.resume(); resolve(response.statusCode === 200) }).on('error', () => resolve(false))
  })
}

async function startGateway() {
  const child = spawn('dotnet', ['exec', gatewayDll, 'server', 'run', `--Gateway:DataDirectory=${gatewayDirectory}`, `--Gateway:FlightSql:Listen=https://127.0.0.1:${flightPort}`], { stdio: ['ignore', 'pipe', 'pipe'] })
  let output = ''
  child.stdout!.on('data', (chunk) => { output += chunk })
  child.stderr!.on('data', (chunk) => { output += chunk })
  gateway = { child, output: () => output }
  for (let i = 0; i < 120; i++) {
    if (await answers(`${homeUrl}/.well-known/openid-configuration`)) return
    await new Promise((resolve) => setTimeout(resolve, 500))
  }
  throw new Error(`the Gateway did not answer. Output:\n${output}`)
}

async function stopGateway() {
  const child = gateway?.child
  gateway = undefined
  if (!child || child.exitCode !== null) return
  const gone = new Promise((resolve) => child.once('exit', resolve))
  child.kill()
  await gone
}

async function listen(handle: http.RequestListener) {
  const server = http.createServer(handle)
  stubs.push(server)
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve))   // held: the stand-in keeps the port it was given until the story ends
  return `http://127.0.0.1:${(server.address() as AddressInfo).port}`
}

const json = (response: http.ServerResponse, value: unknown, status = 200) => { response.writeHead(status, { 'content-type': 'application/json' }); response.end(JSON.stringify(value)) }

async function body(request: http.IncomingMessage) {
  let text = ''
  for await (const chunk of request) text += chunk
  return text
}

/** A tenant: its discovery document, keys, an authorization page that signs Ada in at once and a token endpoint that takes only the app's secret. */
async function startTenant() {
  const { publicKey, privateKey } = generateKeyPairSync('rsa', { modulusLength: 2048 })
  const nonces = new Map<string, string>()
  let authority = ''
  const base = await listen(async (request, response) => {
    const url = new URL(request.url!, 'http://tenant')
    if (url.pathname === '/t/v2.0/.well-known/openid-configuration') json(response, { issuer: authority, authorization_endpoint: `${authority}/authorize`, token_endpoint: `${authority}/token`, jwks_uri: `${authority}/keys` })
    else if (url.pathname === '/t/v2.0/keys') json(response, { keys: [{ ...publicKey.export({ format: 'jwk' }), kid: 'k1' }] })
    else if (url.pathname === '/t/v2.0/authorize') {
      nonces.set('code-ada', url.searchParams.get('nonce')!)
      response.writeHead(302, { location: `${url.searchParams.get('redirect_uri')}?code=code-ada&state=${encodeURIComponent(url.searchParams.get('state')!)}` })
      response.end()
    } else if (url.pathname === '/t/v2.0/token') {
      const form = new URLSearchParams(await body(request))
      if (form.get('client_secret') !== clientSecret) return json(response, { error: 'invalid_client' }, 401)
      const part = (value: unknown) => Buffer.from(JSON.stringify(value)).toString('base64url')
      const input = `${part({ alg: 'RS256', kid: 'k1' })}.${part({ iss: authority, aud: form.get('client_id'), exp: Math.floor(Date.now() / 1000) + 300, sub: 'oid-ada', name: 'Ada Tenant', nonce: nonces.get(form.get('code')!) })}`
      json(response, { id_token: `${input}.${sign('sha256', Buffer.from(input), privateKey).toString('base64url')}` })
    } else json(response, {}, 404)
  })
  authority = `${base}/t/v2.0`
  return authority
}

/** A HashiCorp Vault that signs in any client and holds the app's secret at `secret/identity/entra`. */
function startVault() {
  return listen((request, response) => {
    if (request.url === '/v1/auth/cert/login') json(response, { auth: { client_token: 'e2e-token', lease_duration: 600 } })
    else if (request.url === '/v1/secret/data/identity/entra' && request.headers['x-vault-token'] === 'e2e-token') json(response, { data: { data: { 'client-secret': clientSecret } } })
    else json(response, {}, 404)
  })
}

let authority = ''

test.beforeAll(async () => {
  test.setTimeout(120_000)
  fs.rmSync(root, { recursive: true, force: true })
  fs.mkdirSync(path.join(gatewayDirectory, 'vaults'), { recursive: true })
  authority = await startTenant()
  fs.writeFileSync(path.join(gatewayDirectory, 'vaults', 'corp.yaml'), `schema: connection/2\nkind: hashicorp-vault\nname: corp\nendpoint: ${await startVault()}\nsign_in:\n  method: client_certificate\n`)

  const settings = path.join(gatewayDirectory, 'config', 'server.yaml')
  fs.mkdirSync(path.dirname(settings), { recursive: true })
  fs.writeFileSync(settings, ['schemaVersion: 2', 'tls: { mode: selfSigned }', `management: { enabled: true, listen: https://127.0.0.1:${managementPort} }`, 'public: { listen: https://127.0.0.1:8671 }', ''].join('\n'))
  useStateDatabase(settings, 'signin_gateway')
  joinAtStart(storiesConsole, 'gateway', gatewayDll, gatewayDirectory, gatewayName, 'admin')
  await startGateway()
})

test.afterAll(async () => {
  await stopGateway()
  for (const stub of stubs) stub.close()
})

test('Windows and Entra sign-in are set on the Identity home page, the secret from a vault, and a person signs in through the tenant', async ({ page, context, baseURL, browser }) => {
  test.setTimeout(180_000)
  await signInNewAdmin(page, context, baseURL!, 'Sign-in Admin', `signin-admin-${Date.now()}@example.com`)
  const server = await joinedServer(context.request, gatewayName)

  await page.goto(`/servers/${server}/identity-home`)
  const card = page.getByTestId('identity-upstream-card')
  await expect(card.getByTestId('identity-windows-on')).not.toBeChecked()

  // Windows on: on Linux with a Kerberos account for the home
  await card.getByTestId('identity-windows-on').check()
  await card.getByTestId('identity-windows-account').fill('web')
  await card.getByTestId('identity-upstream-save').click()
  await expect(card.getByTestId('identity-upstream-saved')).toContainText('restart the Gateway')

  // a secret kept in the Gateway's own store is refused, naming the file and the setting, and nothing is written
  await card.getByTestId('identity-entra-on').check()
  await card.getByTestId('identity-entra-tenant').fill(authority)
  await card.getByTestId('identity-entra-client').fill('home-app')
  await card.getByTestId('identity-entra-secret').fill('secret:dbdatakit:gateway:identity:entra')
  await card.getByTestId('identity-upstream-save').click()
  await expect(card.getByTestId('identity-upstream-refusal')).toContainText('`identity.entra.clientSecret` in server.yaml must be a `vault:` reference')
  expect(fs.readFileSync(path.join(gatewayDirectory, 'config', 'server.yaml'), 'utf8')).not.toContain('home-app')

  await card.getByTestId('identity-entra-secret').fill('vault:corp/identity/entra#client-secret')
  await card.getByTestId('identity-upstream-save').click()
  await expect(card.getByTestId('identity-upstream-saved')).toContainText('restart the Gateway')

  // the console takes the change into its configuration repository
  const taken = path.join(scratchDirectory, 'servers', server, 'server.yaml')
  await expect.poll(() => (fs.existsSync(taken) ? fs.readFileSync(taken, 'utf8') : ''), { timeout: 90_000 }).toContain('vault:corp/identity/entra#client-secret')

  await stopGateway()
  await startGateway()

  const adaContext = await browser.newContext({ ignoreHTTPSErrors: true })
  const ada = await adaContext.newPage()
  await ada.goto(`${homeUrl}/sign-in`)
  await expect(ada.getByTestId('identity-sign-in-windows')).toHaveText('Sign in with Windows')
  await ada.getByTestId('identity-sign-in-entra').click()
  await expect(ada.getByTestId('identity-signed-in'), gateway!.output()).toHaveText('Signed in as Ada Tenant.', { timeout: 30_000 })
  await adaContext.close()

  // the page shows what is set, the vault reference unmasked
  await page.goto(`/servers/${server}/identity-home`)
  await expect(card.getByTestId('identity-windows-on')).toBeChecked()
  await expect(card.getByTestId('identity-entra-secret')).toHaveValue('vault:corp/identity/entra#client-secret')
  await expect(page.getByTestId('identity-people')).toContainText('Ada Tenant')
})
