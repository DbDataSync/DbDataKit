import { expect, test } from '@playwright/test'
import { signInNewAdmin } from './people'

// The console signs people in through the identity home of the first Gateway that joined it (the test Gateway joins at its start; this file sorts after first-run, which needs a console with no user). A break-glass
// administrator invites a person on the Users screen; the person makes a passkey at the home's invitation page and signs in to the console through the home, and the Users screen lists them
// with the role the invitation gave. The console keeps no account for them: its own accounts are the break-glass administrators.

test('a person invited on the Users screen signs in to the console through the identity home of the Gateway it joined', async ({ page, context, baseURL, browser }) => {
  test.setTimeout(180_000)
  await signInNewAdmin(page, context, baseURL!, 'Home Admin', `home-admin-${Date.now()}@example.com`)

  // the home is set up by the console itself once the Gateway has joined: no flag, no command
  await expect.poll(async () => (await context.request.get('/api/identity/home')).status(), { timeout: 60_000 }).toBe(200)
  await page.getByTestId('rail-users').click()
  await expect(page.getByTestId('home-people')).toBeVisible()
  await expect(page.getByTestId('users-table')).toContainText('Home Admin')     // the break-glass administrators are listed apart

  // an administrator of the console, invited at the home
  const email = `ada-home-${Date.now()}@example.com`
  await page.getByTestId('home-invite-role-select').selectOption('admin')
  await page.getByTestId('home-invite-email-field').fill(email)
  await page.getByTestId('home-invite-create-button').click()
  const link = await page.getByTestId('home-invite-link').inputValue()
  expect(link).toMatch(/\/invite#.+/)

  // she makes a passkey at the home, then signs in to the console through it
  const adaContext = await browser.newContext({ baseURL, ignoreHTTPSErrors: true })
  const ada = await adaContext.newPage()
  const cdp = await adaContext.newCDPSession(ada)
  await cdp.send('WebAuthn.enable')
  await cdp.send('WebAuthn.addVirtualAuthenticator', {
    options: { protocol: 'ctap2', transport: 'internal', hasResidentKey: true, hasUserVerification: true, isUserVerified: true, automaticPresenceSimulation: true },
  })
  await ada.goto(link)
  await ada.getByTestId('identity-invite-name').fill('Ada Home')
  await ada.getByTestId('identity-invite-enrol').click()
  await expect(ada.getByTestId('identity-invite-done')).toHaveText('Signed in as Ada Home.')
  await ada.goto('/')
  await expect(ada.getByTestId('sign-in-screen')).toBeVisible()
  await ada.getByTestId('sign-in-identity-home').click()
  await expect(ada.getByTestId('home-page')).toBeVisible()
  await expect(ada.getByTestId('signed-in-as')).toContainText('Ada Home')
  // she is an administrator here, and no account of the console
  await ada.getByTestId('rail-users').click()
  await expect(ada.getByTestId('home-person-row-Ada Home').getByTestId('home-person-role')).toHaveText('Administrator')
  await expect(ada.getByTestId('users-table')).not.toContainText('Ada Home')
  await adaContext.close()
})
