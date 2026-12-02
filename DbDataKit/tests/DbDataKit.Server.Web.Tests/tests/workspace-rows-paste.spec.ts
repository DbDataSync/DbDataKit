import { expect, test, type Page, type Route } from '@playwright/test'
import { signInNewAdmin } from './people'
import { GATEWAY, SERVER, mockWorkspace } from './workspace-fake'

// Rows pasted from a spreadsheet into a Store entity's grid (the Rows tab of a Store project): the range is checked against each attribute's type in the
// shared grid, a bad number is flagged and fixed, and the rows are added in one write. The Gateway's store is faked below in the shapes
// `GatewayStoreManagement` answers, as in `workspace-rows.spec.ts`. It signs in a new administrator, so its name sorts after `first-run` and `identity-home`.
test.setTimeout(120_000)

const MODEL = 'regions'

async function mockGatewayStore(page: Page) {
  const writes: { changes: { action: string; entity: string; values: Record<string, unknown> }[] }[] = []
  const rows: { values: Record<string, unknown>; version: number; valid_from: null; valid_to: null }[] = [{ values: { code: 'NE', name: 'North East', quota: 5 }, version: 1, valid_from: null, valid_to: null }]
  const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
  const attribute = (name: string, type: string, kind: string, length: number | null, required: boolean) => ({
    name, title: null, type, kind, length, precision: null, scale: null, required, unique: false, default: null, pattern: null, min: null, max: null, allowed: null, references: null,
  })
  await page.route(`**/relay/${GATEWAY}/api/v1/store/**`, async (route) => {
    const request = route.request()
    const path = decodeURIComponent(new URL(request.url()).pathname.slice(`/relay/${GATEWAY}/api/v1/store`.length))
    if (path === '/models') return json(route, { models: [{ name: MODEL, title: 'Regions', version: 1, entities: ['item'] }] })
    if (path === `/models/${MODEL}/schema`) {
      return json(route, {
        name: MODEL, title: 'Regions', approval: 'none', instances: 'none',
        entities: [{ name: 'item', title: null, key: ['code'], history: 'none', role: 'table', rules: [], attributes: [attribute('code', 'VARCHAR(20)', 'string', 20, true), attribute('name', 'VARCHAR(100)', 'string', 100, true), attribute('quota', 'DECIMAL(10,2)', 'decimal', null, false)] }],
      })
    }
    if (path === `/models/${MODEL}/entities/item/rows`) return json(route, { rows, limit: 25, offset: 0 })
    if (path === `/models/${MODEL}/changes` && request.method() === 'POST') {
      const body = request.postDataJSON() as (typeof writes)[number]
      writes.push(body)
      for (const change of body.changes) rows.push({ values: change.values, version: 1, valid_from: null, valid_to: null })
      return json(route, { applied: body.changes.length })
    }
    return json(route, { error: `There is no store route ${request.method()} ${path}.` }, 404)
  })
  return { writes }
}

test('rows pasted from a spreadsheet into an entity grid are checked, fixed and added in one write', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Rows Paste', `rows-paste-${Date.now()}@example.com`)
  await mockWorkspace(page)
  const store = await mockGatewayStore(page)

  await page.goto(`/servers/${SERVER}`)
  await page.getByTestId('ws-new-project-open').click()
  await page.getByTestId('ws-new-project-id').fill(MODEL)
  await page.getByTestId('ws-new-project-kind').selectOption('store')
  await page.getByTestId('ws-new-project-create').click()
  await page.getByTestId(`ws-new-name-${MODEL}`).fill('rows-paste')
  await page.getByTestId(`ws-new-create-${MODEL}`).click()
  const listed = page.locator('[data-testid="ws-workspace"][data-workspace$="-rows-paste"]')
  await expect(listed).toBeVisible()
  await page.getByTestId(`ws-open-${await listed.getAttribute('data-workspace')}`).click()
  await page.getByTestId('wsp-tab-rows').click()
  await expect(page.locator('[data-testid="sui-row"][data-key="NE"]')).toBeVisible()

  // the range lands on the entity grid while it has the focus, header row and all
  const grid = page.getByTestId('sui-grid')
  await grid.focus()
  await grid.evaluate((element, data) => {
    const transfer = new DataTransfer()
    transfer.setData('text/plain', data)
    element.dispatchEvent(new ClipboardEvent('paste', { clipboardData: transfer, bubbles: true, cancelable: true }))
  }, 'code\tname\tquota\r\nSW\tSouth West\t12.5\r\nNW\tNorth West\tlots\r\n')
  await expect(page.getByTestId('sui-paste')).toBeVisible()
  await expect(page.getByTestId('dg-edit-row')).toHaveCount(2)
  const quota = page.locator('[data-testid="dg-cell"][data-row="1"][data-column="2"]')
  await expect(quota).toHaveAttribute('data-problem', 'A number.')
  await expect(page.getByTestId('sui-paste-add')).toBeDisabled()

  await quota.fill('7')
  await expect(page.getByTestId('sui-paste-add')).toHaveText('Add 2 rows')
  await page.getByTestId('sui-paste-add').click()
  await expect(page.getByTestId('sui-paste')).toHaveCount(0)
  await expect(page.locator('[data-testid="sui-row"][data-key="NW"]')).toContainText('North West')
  expect(store.writes).toEqual([{ changes: [
    { action: 'insert', entity: 'item', values: { code: 'SW', name: 'South West', quota: 12.5 } },
    { action: 'insert', entity: 'item', values: { code: 'NW', name: 'North West', quota: 7 } },
  ] }])
})
