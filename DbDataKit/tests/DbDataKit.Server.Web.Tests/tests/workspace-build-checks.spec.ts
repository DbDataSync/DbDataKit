import { expect, test, type Route } from '@playwright/test'
import { openBuildDraft } from './build-draft'
import { signInNewAdmin } from './people'
import { PRODUCT } from '../../../../Shared/web/shell/src/products'
import { SERVER, mockWorkspace } from './workspace-fake'

// The checks of a Build project's draft that need no database: its tests, its support matrix and a native model's query columns. The Workspace server, and the console's read through a Runner, are mocked in the page (`workspace-fake.ts`). It signs in a new administrator, so its name sorts after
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

test('Describe columns on a native model writes the query columns into its file', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Build Describe', `workspace-build-describe-${Date.now()}@example.com`)
  const fake = await mockWorkspace(page)
  const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
  const runner = 'runner-1'
  const asked: unknown[] = []
  await page.route('**/api/instances', (route) => route.request().method() === 'GET'
    ? json(route, [
      { id: SERVER, name: 'Workspace server', url: 'https://workspace.invalid', product: PRODUCT.workspace, version: '1', apiVersion: 1, reachable: true, ready: true, problem: null, pairedAt: null },
      { id: runner, name: 'runners-eu', url: 'https://runner.invalid', product: PRODUCT.runner, version: '1', apiVersion: 1, reachable: true, ready: true, problem: null, pairedAt: null },
    ])
    : route.fallback())
  await page.route('**/api/workspace-catalog/**', (route) => {
    const url = new URL(route.request().url())
    const base = { runner, runner_name: 'runners-eu', package: 'described', connection: 'warehouse' }
    if (url.pathname.endsWith('/channels')) return json(route, { ...base, slot: 'warehouse', default: 'dev', channels: [{ channel: 'dev', production: false, bound: true, bound_to: 'warehouse-dev' }] })
    if (url.pathname.endsWith('/describe')) {
      asked.push(route.request().postDataJSON())
      return json(route, { ...base, state: 'done', run_id: 'run-describe-1', link: `/servers/${runner}/runs?run=run-describe-1`, channel: 'dev', production: false,
        engine: 'postgres', columns: [{ name: 'id', type: 'int', nullable: false }, { name: 'total', type: 'decimal(12,2)', nullable: true }] })
    }
    return json(route, { error: 'There is no such call.' }, 404)
  })
  await openBuildDraft(page, 'described', 'described-native')
  const files = fake.files('described', 'described-native')!
  files.set('connections/warehouse.yaml', 'schema: connection/2\nname: warehouse\nengine: postgres\n')
  files.set('models/src/nums.yml', 'name: src.nums\nkind:\n  native:\n    query: SELECT id, total FROM nums\n')
  await page.reload()
  await page.locator('[data-testid="wsp-file"][data-path="models/src/nums.yml"]').click()
  const card = page.getByTestId('wsp-build-query-columns')
  await card.getByTestId('wsp-describe-go').click()
  await expect(card.getByTestId('wsp-describe-summary')).toHaveText('2 columns: id int, total decimal(12,2) null')
  await card.getByTestId('wsp-describe-use').click()
  await expect(page.getByTestId('wsp-dirty')).toBeVisible()
  await page.getByTestId('wsp-save').click()
  await expect.poll(() => files.get('models/src/nums.yml')).toContain('DECIMAL(12, 2)')
  expect(files.get('models/src/nums.yml')).toContain('type: INTEGER')
  expect(files.get('models/src/nums.yml')).toContain('nullable: false')
  expect(asked).toEqual([{ runner, channel: 'dev', connection: 'warehouse', sql: 'SELECT id, total FROM nums' }])
})
