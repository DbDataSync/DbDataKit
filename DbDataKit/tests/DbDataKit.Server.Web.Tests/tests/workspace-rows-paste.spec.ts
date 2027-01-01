import { expect, test, type BrowserContext, type Page, type Route } from '@playwright/test'
import { signInNewAdmin } from './people'
import { GATEWAY, SERVER, mockWorkspace } from './workspace-fake'

// Rows pasted from a spreadsheet into a Store entity's grid (the Rows tab of a Store project): the range is checked against each attribute's type in the
// shared grid, a bad number is flagged and fixed, and the rows are added in one write; rows whose key exists update those rows in the same write, on
// the version read when they were pasted, and a row changed meanwhile refuses the whole write. The Gateway's store is faked below in the shapes
// `GatewayStoreManagement` answers, as in `workspace-rows.spec.ts`. It signs in a new administrator, so its name sorts after `first-run` and `identity-home`.
test.setTimeout(120_000)

const MODEL = 'regions'

async function mockGatewayStore(page: Page) {
  const writes: { changes: { action: string; entity: string; key?: Record<string, unknown>; expected_version?: number; values: Record<string, unknown> }[] }[] = []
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
    if (path === `/models/${MODEL}/entities/item/row`) {
      const found = rows.find((row) => row.values.code === new URL(request.url()).searchParams.get('key.code'))
      return found ? json(route, found) : json(route, { error: 'There is no such row.' }, 404)
    }
    if (path === `/models/${MODEL}/changes` && request.method() === 'POST') {
      const body = request.postDataJSON() as (typeof writes)[number]
      // the Store applies a batch in one transaction: a stale version refuses all of it, naming the row
      for (const change of body.changes) {
        if (change.action !== 'update') continue
        const current = rows.find((row) => row.values.code === change.key!.code)!
        if (current.version !== change.expected_version) {
          return json(route, { error: `\`item\` row (code=${current.values.code}) is at version ${current.version}, not ${change.expected_version}: it changed since it was read.`, expected_version: change.expected_version, current_version: current.version }, 409)
        }
      }
      writes.push(body)
      for (const change of body.changes) {
        if (change.action === 'update') {
          const current = rows.find((row) => row.values.code === change.key!.code)!
          current.values = { ...current.values, ...change.values }
          current.version++
        } else rows.push({ values: change.values, version: 1, valid_from: null, valid_to: null })
      }
      return json(route, { applied: body.changes.length })
    }
    return json(route, { error: `There is no store route ${request.method()} ${path}.` }, 404)
  })
  return { writes, rows }
}

/** Signs in a new administrator, makes a store project and a workspace of it named `name`, and opens its Rows tab with the fake store's rows. */
async function openRows(page: Page, context: BrowserContext, baseURL: string, name: string) {
  await signInNewAdmin(page, context, baseURL, 'Rows Paste', `${name}-${Date.now()}@example.com`)
  await mockWorkspace(page)
  const store = await mockGatewayStore(page)

  await page.goto(`/servers/${SERVER}`)
  await page.getByTestId('ws-new-project-open').click()
  await page.getByTestId('ws-new-project-id').fill(MODEL)
  await page.getByTestId('ws-new-project-kind').selectOption('store')
  await page.getByTestId('ws-new-project-create').click()
  await page.getByTestId(`ws-new-name-${MODEL}`).fill(name)
  await page.getByTestId(`ws-new-create-${MODEL}`).click()
  const listed = page.locator(`[data-testid="ws-workspace"][data-workspace$="-${name}"]`)
  await expect(listed).toBeVisible()
  await page.getByTestId(`ws-open-${await listed.getAttribute('data-workspace')}`).click()
  await page.getByTestId('wsp-tab-rows').click()
  await expect(page.locator('[data-testid="sui-row"][data-key="NE"]')).toBeVisible()
  return store
}

/** Pastes a range on the entity grid while it has the focus, header row and all, as a spreadsheet's copy lands. */
async function pasteOnGrid(page: Page, data: string) {
  const grid = page.getByTestId('sui-grid')
  await grid.focus()
  await grid.evaluate((element, text) => {
    const transfer = new DataTransfer()
    transfer.setData('text/plain', text)
    element.dispatchEvent(new ClipboardEvent('paste', { clipboardData: transfer, bubbles: true, cancelable: true }))
  }, data)
}

test('rows pasted from a spreadsheet into an entity grid are checked, fixed and added in one write', async ({ page, context, baseURL }) => {
  const store = await openRows(page, context, baseURL!, 'rows-paste')

  await pasteOnGrid(page, 'code\tname\tquota\r\nSW\tSouth West\t12.5\r\nNW\tNorth West\tlots\r\n')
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

test('pasted rows whose key exists update those rows in the same write, and a row changed meanwhile is refused naming its key', async ({ page, context, baseURL }) => {
  const store = await openRows(page, context, baseURL!, 'rows-update')

  // NE as stored, NE's quota changed, and a new row: one update, one insert, nothing written yet
  await pasteOnGrid(page, 'code\tname\tquota\r\nNE\tNorth East\t9\r\nSE\tSouth East\t4\r\n')
  await expect(page.getByTestId('sui-paste-add')).toHaveText('Add 1 row, update 1 row')

  // someone changes NE after it was read: the write is refused naming NE's key, and nothing of it is applied
  const ne = store.rows.find((row) => row.values.code === 'NE')!
  ne.values = { ...ne.values, name: 'North-East' }
  ne.version = 2
  await page.getByTestId('sui-paste-add').click()
  await expect(page.getByTestId('sui-error')).toContainText('`item` row (code=NE) is at version 2, not 1')
  expect(store.writes).toEqual([])
  expect(store.rows.map((row) => row.values.code)).toEqual(['NE'])

  // the keys are read again after the refusal: the same paste now updates NE on version 2 and adds SE, in one write
  await expect(page.getByTestId('sui-paste-add')).toHaveText('Add 1 row, update 1 row')
  await page.getByTestId('sui-paste-add').click()
  await expect(page.getByTestId('sui-paste')).toHaveCount(0)
  await expect(page.locator('[data-testid="sui-row"][data-key="SE"]')).toContainText('South East')
  expect(store.writes).toEqual([{ changes: [
    { action: 'update', entity: 'item', key: { code: 'NE' }, expected_version: 2, values: { name: 'North East', quota: 9 } },
    { action: 'insert', entity: 'item', values: { code: 'SE', name: 'South East', quota: 4 } },
  ] }])

  // the same rows pasted again change nothing: both are counted as the same as stored and the button sends nothing
  await pasteOnGrid(page, 'code\tname\tquota\r\nNE\tNorth East\t9\r\nSE\tSouth East\t4\r\n')
  await expect(page.getByTestId('sui-paste-unchanged')).toHaveText('2 rows are the same as stored')
  await expect(page.getByTestId('sui-paste-add')).toBeDisabled()
  await page.getByTestId('sui-paste-cancel').click()

  // an empty cell over a stored value is said on the button; a row with no key is marked, not sent and kept
  await pasteOnGrid(page, 'code\tname\tquota\r\nNE\tNorth East\t\r\n\tNowhere\t1\r\n')
  await expect(page.getByTestId('sui-paste-add')).toHaveText('Update 1 row, clearing 1 value')
  await expect(page.locator('[data-testid="dg-cell"][data-row="1"][data-column="0"]')).toHaveAttribute('data-problem', 'The key is needed to add or update a row.')
  await expect(page.getByTestId('sui-paste-keyless')).toHaveText('1 row has no key and is not sent')
  await page.getByTestId('sui-paste-add').click()
  await expect(page.getByTestId('dg-edit-row')).toHaveCount(1)
  await expect(page.locator('[data-testid="dg-cell"][data-row="0"][data-column="1"]')).toHaveValue('Nowhere')
  expect(store.writes.at(-1)).toEqual({ changes: [{ action: 'update', entity: 'item', key: { code: 'NE' }, expected_version: 3, values: { quota: null } }] })
})
