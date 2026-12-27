import { expect, test, type Page } from '@playwright/test'
import { signInNewAdmin } from './people'
import { GATEWAY, SERVER, mockWorkspace, type FakeWorkspace } from './workspace-fake'

// The forms of a semantic file in a draft of a Build project: its saved queries (`queries:`) and its access rules (`access:`), each checked as it is changed and published to a Gateway once the check is clean. The Workspace server is faked in the
// page (`workspace-fake.ts`), which reports a query that does not translate and a rules table that is no model, as Build's check does. It signs in a new administrator, so its name sorts after `first-run` and `identity-home`.
test.setTimeout(120_000)

const SEMANTIC = [
  'version: "0.3"', 'name: sales', 'dimensions:', '  customers:', '    attributes:',
  '      region: {type: string, bindings: {default: {table: staging.orders, column: region}}}',
  'measures:', '  sales.net: {type: number, source: default, agg: sum, of: {table: staging.orders, column: amount}}', '',
].join('\n')

/** A Build draft with a semantic file, opened at it. */
async function openSemantic(page: Page, fake: FakeWorkspace, id: string) {
  await page.goto(`/servers/${SERVER}`)
  await page.getByTestId('ws-new-project-open').click()
  await page.getByTestId('ws-new-project-id').fill(id)
  await page.getByTestId('ws-new-project-kind').selectOption('build')
  await page.getByTestId('ws-new-project-create').click()
  await page.getByTestId(`ws-new-name-${id}`).fill(`${id}-edit`)
  await page.getByTestId(`ws-new-create-${id}`).click()
  const listed = page.locator(`[data-testid="ws-workspace"][data-workspace$="-${id}-edit"]`)
  await expect(listed).toBeVisible()
  fake.files(id, `${id}-edit`)!.set('semantic/sales.yml', SEMANTIC)
  await page.getByTestId(`ws-open-${await listed.getAttribute('data-workspace')}`).click()
  await page.locator('[data-testid="wsp-file"][data-path="semantic/sales.yml"]').click()
  await expect(page.getByTestId('schema-form')).toBeVisible()
}

/** Makes the package and publishes it to the Gateway: what the console was asked is what was sent. */
async function publish(page: Page, fake: FakeWorkspace, id: string) {
  await page.getByTestId('wsp-nav-files').click()
  await page.getByTestId('wsp-tab-builds').click()
  await page.getByTestId('wsp-build').click()
  const built = page.locator('[data-testid="wsp-build-detail"][data-status="succeeded"]')
  await expect(built).toBeVisible({ timeout: 15_000 })
  await built.getByTestId('wsp-publish-target').selectOption(GATEWAY)
  await built.getByTestId('wsp-publish').click()
  await expect.poll(() => fake.published.at(-1)?.body.target).toBe(GATEWAY)
  expect(fake.published.at(-1)!.project).toBe(id)
}

test('a saved query with a list parameter is added, its translation error is shown at its line, fixed and published', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Query Forms', `workspace-semantic-queries-${Date.now()}@example.com`)
  const fake = await mockWorkspace(page)
  await openSemantic(page, fake, 'queries')
  await page.getByTestId('form-add-queries').click()
  await page.getByTestId('wsp-query-new-name').fill('by_region')
  await page.getByTestId('wsp-query-new').click()
  await page.getByTestId('wsp-query-by_region-sql').fill('SELECT customers.region FROM sales JOIN other ON 1 = 1\nWHERE customers.region IN (:regions)')
  await page.getByTestId('wsp-query-by_region-newparam').fill('regions')
  await page.getByTestId('wsp-query-by_region-addparam').click()
  await page.getByTestId('wsp-param-by_region-regions-for').fill('customers.region')
  await page.getByTestId('wsp-param-by_region-regions-many').check()
  const finding = page.locator('[data-testid="wsp-live-finding"][data-code="DDB-617"]')
  await expect(finding).toContainText('line ')
  await expect(finding).toContainText('query_invalid')
  await page.getByTestId('wsp-query-by_region-sql').fill('SELECT customers.region, MEASURE(sales.net) FROM sales\nWHERE customers.region IN (:regions)')
  await expect(page.getByTestId('wsp-live')).toHaveAttribute('data-state', 'current')
  await expect(finding).toHaveCount(0)
  expect(fake.files('queries', 'queries-edit')!.get('semantic/sales.yml')).toContain('many: true')
  await publish(page, fake, 'queries')
})

test('a column rule is added, a rules table that is no model is reported, fixed and published', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Access Forms', `workspace-semantic-access-${Date.now()}@example.com`)
  const fake = await mockWorkspace(page)
  await openSemantic(page, fake, 'access')
  await page.getByTestId('form-add-access').click()
  await page.getByTestId('wsp-access-addcolumn').click()
  await page.getByTestId('wsp-access-column-0-subject').fill('analysts')
  await page.getByTestId('wsp-access-column-0-column').fill('region')
  await page.getByTestId('wsp-access-column-0-treatment').selectOption('mask')
  await page.getByTestId('wsp-access-addrow').click()
  const rule = 'wsp-access-row-0-group-0-rule-0'
  await page.getByTestId(`${rule}-table`).fill('marts.security_rules')
  await page.getByTestId(`${rule}-subject`).fill('person_group')
  await page.getByTestId(`${rule}-newpair`).fill('region')
  await page.getByTestId(`${rule}-addpair`).click()
  const finding = page.locator('[data-testid="wsp-live-finding"][data-code="DDB-611"]')
  await expect(finding).toContainText('`marts.security_rules` is not a model of the project.')
  await expect(finding).toContainText('line ')
  await page.getByTestId(`${rule}-table`).fill('staging.orders')
  await expect(page.getByTestId('wsp-live')).toHaveAttribute('data-state', 'current')
  await expect(finding).toHaveCount(0)
  expect(fake.files('access', 'access-edit')!.get('semantic/sales.yml')).toContain('treatment: mask')
  await publish(page, fake, 'access')
})
