import { expect, test } from '@playwright/test'
import { openBuildDraft } from './build-draft'
import { signInNewAdmin } from './people'
import { mockWorkspace } from './workspace-fake'

// The checks of a Build project's draft that need no database: its tests and its support matrix. The Workspace server is mocked in the page (`workspace-fake.ts`). It signs in a new administrator, so its name sorts after
// `first-run` and `identity-home`.
test.setTimeout(120_000)

test('a failing model test of a Build project shows its violating rows', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Build Tests', `workspace-build-tests-${Date.now()}@example.com`)
  const fake = await mockWorkspace(page)
  await openBuildDraft(page, 'checks', 'checks-run')
  fake.files('checks', 'checks-run')!.set('tests/models/marts/orders.yml', 'wrong: the expected total\n')
  await page.getByTestId('wsp-tab-tests').click()
  await page.getByTestId('wsp-build-tests-run').click()
  await expect(page.getByTestId('wsp-build-test-result')).toHaveAttribute('data-ok', 'false')
  const failing = page.locator('[data-testid="wsp-build-test"][data-status="fail"]')
  await expect(failing).toContainText('marts/orders')
  await expect(failing.getByTestId('wsp-build-test-row')).toContainText('40.00')
  // the test's file opens from the result
  await failing.getByTestId('wsp-build-test-open').click()
  await expect(page.getByTestId('wsp-editor')).toHaveAttribute('data-path', 'tests/models/marts/orders.yml')
})

test('a Build project shows the support matrix for the engines of its connections', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Build Support', `workspace-build-support-${Date.now()}@example.com`)
  const fake = await mockWorkspace(page)
  await openBuildDraft(page, 'support', 'support-look')
  fake.files('support', 'support-look')!.set('connections/warehouse.yaml', 'schema: connection/2\nname: warehouse\nengine: postgres\n')
  await page.getByTestId('wsp-tab-support').click()
  await expect(page.getByTestId('wsp-build-support-target')).toHaveText(['postgres'])
  await expect(page.getByTestId('wsp-build-support-row')).toHaveAttribute('data-construct', 'qualify')
  await expect(page.getByTestId('wsp-build-support-docs')).toHaveAttribute('href', '/docs/build/reference/matrix')
})
