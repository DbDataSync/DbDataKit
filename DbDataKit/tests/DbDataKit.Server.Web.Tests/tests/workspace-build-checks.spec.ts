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

test('a comparison of two tables of a Build project shows no value unless Show values is ticked', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Build Compare', `workspace-build-compare-${Date.now()}@example.com`)
  const fake = await mockWorkspace(page)
  const json = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) })
  const asked: { task: string; inputs: Record<string, string>; answer: boolean }[] = []
  await page.route((url) => url.pathname === '/api/deploys', (route) => route.request().method() === 'GET'
    ? json(route, { deploys: [{ id: 'deploy-1', build: 'b1', outcome: 'ok', product: 'runner', target: 'runner-1', target_name: 'runners-eu', name: 'compared', channel: 'dev', version: 1, mode: 'serve', tasks: ['compare'] }] })
    : route.fallback())
  await page.route((url) => url.pathname === '/api/deploys/deploy-1/runs', async (route) => {
    const sent = route.request().postDataJSON() as { task: string; inputs: Record<string, string>; answer: boolean }
    asked.push(sent)
    const values = sent.inputs.show_values === 'true'
    const data = {
      connection: 'warehouse', against_connection: null, left: { table: 'marts.orders', rows: 3, columns: 2 }, right: { table: 'marts.orders_copy', rows: 3, columns: 2 }, key: { columns: ['id'], source: 'grain' },
      schema: { compared_columns: ['id', 'amount'], only_left: [], only_right: [], not_compared: [], type_differences: [] }, duplicate_keys: { left: 0, right: 0 },
      rows: { compared: true, only_left: 0, only_right: 0, matched: 3, differing: 1, differing_by_column: { amount: 1 }, partial: null },
      column_stats: [{ column: 'amount', left_non_null: 3, right_non_null: 3, ...(values ? { left_min: '1.00', left_max: '40.00', right_min: '1.00', right_max: '41.00' } : {}) }],
      samples: values ? { only_left: [], only_right: [], differing: [{ key: { id: '1' }, columns: { amount: { left: '40.00', right: '41.00' } } }] } : null, identical: false,
    }
    await json(route, { state: 'done', run_id: 'run-1', runner: 'runner-1', runner_name: 'runners-eu', channel: 'dev', production: false, link: '/servers/runner-1/runs?run=run-1', answer: { view: 'compare', exit_code: 1, document: { data } } })
  })
  await openBuildDraft(page, 'compared', 'compared-tables')
  fake.files('compared', 'compared-tables')!.set('connections/warehouse.yaml', 'schema: connection/2\nname: warehouse\nengine: postgres\n')
  await page.reload()
  await page.getByTestId('wsp-tab-compare').click()
  await page.getByTestId('wsp-compare-connection').selectOption('warehouse')
  await page.getByTestId('wsp-compare-table').fill('marts.orders')
  await page.getByTestId('wsp-compare-against').fill('marts.orders_copy')
  await page.getByTestId('wsp-compare-run').click()
  await expect(page.getByTestId('wsp-compare-differing')).toHaveAttribute('data-column', 'amount')
  await expect(page.getByTestId('wsp-compare-samples')).toHaveCount(0)
  await expect(page.getByTestId('wsp-build-compare')).not.toContainText('40.00')
  await page.getByTestId('wsp-compare-values').check()
  await page.getByTestId('wsp-compare-run').click()
  await expect(page.getByTestId('wsp-compare-samples')).toContainText('amount 40.00 -> 41.00')
  expect(asked[0]).toMatchObject({ task: 'compare', answer: true, inputs: { connection: 'warehouse', table: 'marts.orders', against: 'marts.orders_copy' } })
  expect(asked[0]!.inputs.show_values).toBeUndefined()
  expect(asked[1]!.inputs.show_values).toBe('true')
})
