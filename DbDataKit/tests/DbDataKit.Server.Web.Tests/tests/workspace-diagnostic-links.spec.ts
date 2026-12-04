import { expect, test } from '@playwright/test'
import { signInNewAdmin } from './people'
import { SERVER, mockWorkspace } from './workspace-fake'

// A finding's code of Build's (`DDB-301`) in a build project's check is a link to its section of Build's diagnostic codes, the page the console serves from DbDataBuild/docs/reference
// at /docs/build/reference/diagnostics. The link opens a new tab, so the draft stays where it was. The Workspace server is mocked in the page (`workspace-fake.ts`); the docs are the console's own
// files, as built. It signs in a new administrator, so its name sorts after `first-run` and `identity-home`.
test.setTimeout(120_000)

test('a diagnostic code in a build project\'s check opens its section of Build\'s docs', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Diagnostic Reader', `workspace-diagnostic-links-${Date.now()}@example.com`)
  await mockWorkspace(page)
  await page.goto(`/servers/${SERVER}`)
  await page.getByTestId('ws-new-project-open').click()
  await page.getByTestId('ws-new-project-id').fill('codes')
  await page.getByTestId('ws-new-project-kind').selectOption('build')
  await page.getByTestId('ws-new-project-create').click()
  await page.getByTestId('ws-new-name-codes').fill('codes-edit')
  await page.getByTestId('ws-new-create-codes').click()
  const listed = page.locator('[data-testid="ws-workspace"][data-workspace$="-codes-edit"]')
  await expect(listed).toBeVisible()
  await page.getByTestId(`ws-open-${await listed.getAttribute('data-workspace')}`).click()
  await expect(page.getByTestId('wsp-page')).toBeVisible()

  // a model that reads a table nothing defines: the check reports DDB-301
  await page.getByTestId('wsp-tab-changes').click()
  await page.getByTestId('wsp-new-path').fill('models/staging/bad.sql')
  await page.getByTestId('wsp-new-file').click()
  await expect(page.getByTestId('wsp-editor')).toHaveAttribute('data-path', 'models/staging/bad.sql')
  await page.getByTestId('wsp-code').locator('.monaco-editor').click()
  await page.keyboard.insertText('SELECT * FROM nowhere')
  await page.getByTestId('wsp-save').click()
  await expect(page.getByTestId('wsp-dirty')).toHaveCount(0)
  await page.getByTestId('wsp-tab-models').click()
  await page.getByTestId('wsp-build-check').click()
  const link = page.locator('[data-testid="wsp-check-finding"][data-code="DDB-301"] [data-testid="wsp-diagnostic-docs"]')
  await expect(link).toHaveAttribute('href', '/docs/build/reference/diagnostics#ddb-301')

  // the link opens Build's page of codes in a new tab, at the code's own section; the draft stays open in the first
  const [docs] = await Promise.all([context.waitForEvent('page'), link.click()])
  await expect(docs).toHaveURL(/\/docs\/build\/reference\/diagnostics#ddb-301$/)
  await expect(docs.getByTestId('docs-content')).toContainText('Diagnostic codes')
  await expect(docs.getByTestId('docs-content').locator('#ddb-301')).toBeInViewport()
  await expect(docs.getByTestId('docs-nav').getByRole('link', { name: 'Diagnostic codes' })).toHaveClass(/active/)
  await expect(page.getByTestId('wsp-page')).toBeVisible()

  // a link between Build's pages crosses folders: from a reference page back to the concepts at the top
  await docs.goto('/docs/build/concepts')
  await docs.getByTestId('docs-content').locator('a[href="/docs/build/reference/diagnostics"]').first().click()
  await expect(docs).toHaveURL(/\/docs\/build\/reference\/diagnostics$/)
  await docs.close()
})
