import { expect, type APIRequestContext, type BrowserContext, type Page } from '@playwright/test'
import { execFileSync } from 'node:child_process'
import path from 'node:path'
import { fileURLToPath } from 'node:url'
import { scratchDirectory } from '../playwright.config'

const repoRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../../../..')
const consoleDll = path.join(repoRoot, 'DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll')

/**
 * Makes a new administrator the way an installer would (an invitation from the command line) and signs them in on `page` with a passkey held by a virtual authenticator of that page's browser context. Each person needs a
 * context of their own: a passkey lives in one authenticator, and a session in one context. The first-run invitation is not used (the first-run story spends it).
 */
export async function signInNewAdmin(page: Page, context: BrowserContext, baseURL: string, name: string, email: string) {
  await signInNewPerson(page, context, baseURL, name, email, 'admin')
}

/**
 * A new person of the role given. An administrator is one of the console's break-glass administrators, invited from the command line. Anyone else is a person of the identity home (the
 * console keeps no other accounts): invited at the home by `by` (an administrator's requests) through the relay, as the Users screen does, enrolled at the home's invitation page, and signed in
 * to the console through the home. The home is the first Gateway that joined the test console (the test Gateway, which joins at its start).
 */
export async function signInNewPerson(page: Page, context: BrowserContext, baseURL: string, name: string, email: string, role: 'admin' | 'viewer', by?: APIRequestContext) {
  await addAuthenticator(page, context)
  if (role === 'admin') {
    const made = execFileSync('dotnet', ['exec', consoleDll, 'user', 'invite', '--email', email, '--url', baseURL, '--repo', scratchDirectory], { encoding: 'utf8' })
    await page.goto(`/invite#${/\/invite#(\S+)/.exec(made)![1]}`)
    await page.getByTestId('invite-name-input').fill(name)
    await page.getByTestId('invite-enrol-button').click()
    await expect(page.getByTestId('home-page')).toBeVisible()
    return
  }
  if (!by) throw new Error('A person of the identity home is invited by an administrator: pass their requests.')
  await expect.poll(async () => (await by.get('/api/identity/home')).status(), { timeout: 60_000, message: 'the console has no identity home: no Gateway has joined' }).toBe(200)
  const home = (await (await by.get('/api/identity/home')).json()) as { server: string; app: string }
  const invited = await by.post(`/relay/${encodeURIComponent(home.server)}/api/v1/identity/people`, { data: { email, role, app: home.app, server: home.server } })
  expect(invited.status(), await invited.text()).toBe(200)
  await page.goto(((await invited.json()) as { url: string }).url)
  await page.getByTestId('identity-invite-name').fill(name)
  await page.getByTestId('identity-invite-enrol').click()
  await expect(page.getByTestId('identity-invite-done')).toHaveText(`Signed in as ${name}.`)
  await page.goto(baseURL)
  await page.getByTestId('sign-in-identity-home').click()
  await expect(page.getByTestId('home-page')).toBeVisible()
}

async function addAuthenticator(page: Page, context: BrowserContext) {
  const cdp = await context.newCDPSession(page)
  await cdp.send('WebAuthn.enable')
  await cdp.send('WebAuthn.addVirtualAuthenticator', {
    options: { protocol: 'ctap2', transport: 'internal', hasResidentKey: true, hasUserVerification: true, isUserVerified: true, automaticPresenceSimulation: true },
  })
}
