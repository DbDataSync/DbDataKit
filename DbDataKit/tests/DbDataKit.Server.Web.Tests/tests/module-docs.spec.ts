import { expect, test } from '@playwright/test'
import { signInNewAdmin, signInNewPerson } from './people'

// The console's own docs entry (plan 13a, U11): every module that registers docs in its package.json is listed, and a module's docs open in the console's frame under /docs/<module>, through the same viewer
// the module showed inside its server's screens. The reader is a viewer of the identity home, invited there by a break-glass administrator: the docs are readable by every role. This file is named to run
// after first-run.spec.ts and identity-home.spec.ts (files run in name order): redeeming any invitation spends the first-run one, which those stories need, and the home is the Gateway first-run pairs.
test('the docs of every module are listed, and a module\'s page opens in the console with its pictures and its links', async ({ browser, page: adminPage, context, baseURL }) => {
  await signInNewAdmin(adminPage, context, baseURL!, 'Docs Administrator', `docs-admin-${Date.now()}@example.com`)
  const readerContext = await browser.newContext({ baseURL, ignoreHTTPSErrors: true })
  const page = await readerContext.newPage()
  await signInNewPerson(page, readerContext, baseURL!, 'Docs Reader', `docs-reader-${Date.now()}@example.com`, 'viewer', context.request)

  // The console-level entry lists the module.
  await page.getByTestId('rail-docs').click()
  await expect(page).toHaveURL(/\/docs$/)
  await expect(page.getByTestId('docs-directory')).toBeVisible()
  await page.getByTestId('docs-module-sync').click()

  // Its index, in the order of the module's ordering file, under the module's own route.
  await expect(page).toHaveURL(/\/docs\/sync$/)
  await expect(page.getByTestId('docs-index')).toContainText('DbDataSync')
  const nav = page.getByTestId('docs-nav').getByRole('link')
  await expect(nav.first()).toHaveText('Install')
  await expect(nav.nth(1)).toHaveText('Configuration')

  // A page of the module under its own route (Sync's pages have no pictures since its screens went with the Sync server, plan 33 SC23; the generator's handling of pictures is moduleDocs.test.mjs's).
  await page.getByTestId('docs-nav').getByRole('link', { name: 'Getting started' }).click()
  await expect(page).toHaveURL(/\/docs\/sync\/getting-started$/)
  await expect(page.getByTestId('docs-content')).toContainText('Your first replication')

  // A link between pages stays under the module's route and lands on the heading.
  await page.goto('/docs/sync/replication-concepts')
  await page.getByTestId('docs-content').getByRole('link', { name: 'descriptor driver' }).first().click()
  await expect(page).toHaveURL(/\/docs\/sync\/drivers-and-libraries#descriptor-drivers$/)
  await expect(page.getByTestId('docs-content').locator('#descriptor-drivers')).toBeInViewport()

  // A module with no docs, and a page that is not there, say so.
  await page.goto('/docs/nothing-here')
  await expect(page.getByTestId('docs-module-unknown')).toBeVisible()
  await page.goto('/docs/sync/no-such-page')
  await expect(page.getByTestId('docs-not-found')).toBeVisible()
})
