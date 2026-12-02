import { expect, test, type Locator } from '@playwright/test'
import { signInNewAdmin } from './people'
import { SERVER, mockWorkspace } from './workspace-fake'

// A sample's table file of a Build project edited in the grid: three rows pasted from a spreadsheet, a bad date flagged against its column's type (from
// the model that declares the table), fixed, and saved. The Workspace server is mocked in the page (`workspace-fake.ts`). It signs in a new
// administrator, so its name sorts after `first-run` and `identity-home`.
test.setTimeout(120_000)

const MODEL = ['name: staging.customers', 'kind: mapped', 'grain: [customer_id]', 'columns:', '  - {name: customer_id, type: BIGINT, nullable: false}', '  - {name: name, type: VARCHAR}', '  - {name: joined_on, type: DATE}', ''].join('\n')

/** What a spreadsheet puts on the clipboard for a range: tab-separated cells, CRLF between rows, the header row first. */
const COPIED = 'customer_id\tname\tjoined_on\r\n1\tAda\t2024-01-05\r\n2\tGrace\t2024-02-30\r\n3\tLinus\t2024-03-09\r\n'

/** A paste as the browser delivers one from the system clipboard: a `paste` event on the focused cell carrying the copied text. */
async function paste(target: Locator, text: string) {
  await target.focus()
  await target.evaluate((element, data) => {
    const transfer = new DataTransfer()
    transfer.setData('text/plain', data)
    element.dispatchEvent(new ClipboardEvent('paste', { clipboardData: transfer, bubbles: true, cancelable: true }))
  }, text)
}

test('a table file takes three rows pasted from a spreadsheet, flags a bad date, and saves once it is fixed', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Table Files', `workspace-table-file-${Date.now()}@example.com`)
  const fake = await mockWorkspace(page)
  await page.goto(`/servers/${SERVER}`)
  await page.getByTestId('ws-new-project-open').click()
  await page.getByTestId('ws-new-project-id').fill('samples')
  await page.getByTestId('ws-new-project-kind').selectOption('build')
  await page.getByTestId('ws-new-project-create').click()
  await page.getByTestId('ws-new-name-samples').fill('grid')
  await page.getByTestId('ws-new-create-samples').click()
  const listed = page.locator('[data-testid="ws-workspace"][data-workspace$="-grid"]')
  await expect(listed).toBeVisible()
  // the draft has the model of the source table and its sample's table file, with the columns named and no rows yet
  const files = fake.files('samples', 'grid')!
  files.set('models/staging/customers.yml', MODEL)
  files.set('samples/staging/customers.yaml', 'columns: [customer_id, name, joined_on]\nrows: []\n')
  await page.getByTestId(`ws-open-${await listed.getAttribute('data-workspace')}`).click()
  await expect(page.getByTestId('wsp-page')).toBeVisible()

  await page.locator('[data-testid="wsp-file"][data-path="samples/staging/customers.yaml"]').click()
  await expect(page.getByTestId('wsp-table-file')).toHaveAttribute('data-mode', 'grid')
  await expect(page.getByTestId('wsp-table-file-summary')).toContainText('models/staging/customers.yml')

  // a row to paste into, then the range copied from the spreadsheet, header and all
  await page.getByTestId('dg-add-row').click()
  const cell = (row: number, column: number) => page.locator(`[data-testid="dg-cell"][data-row="${row}"][data-column="${column}"]`)
  await paste(cell(0, 0), COPIED)
  await expect(page.getByTestId('dg-paste-note')).toContainText('Pasted 3 rows; the first row named the columns and was left out')
  await expect(page.getByTestId('dg-edit-row')).toHaveCount(3)
  await expect(cell(1, 1)).toHaveValue('Grace')

  // 2024-02-30 is no day: the cell and the list under the grid say so
  await expect(cell(1, 2)).toHaveAttribute('data-problem', 'A date as YYYY-MM-DD.')
  await expect(page.getByTestId('dg-problem')).toHaveCount(1)
  await expect(page.getByTestId('dg-problem')).toContainText('Row 2, Joined on')

  await cell(1, 2).fill('2024-02-29')
  await expect(page.getByTestId('dg-problems')).toHaveCount(0)
  await expect(page.getByTestId('wsp-dirty')).toBeVisible()
  await page.getByTestId('wsp-save').click()
  await expect(page.getByTestId('wsp-dirty')).toHaveCount(0)
  expect(files.get('samples/staging/customers.yaml')).toBe('columns: [customer_id, name, joined_on]\nrows:\n  - [1, Ada, 2024-01-05]\n  - [2, Grace, 2024-02-29]\n  - [3, Linus, 2024-03-09]\n')

  // the same text as YAML
  await page.getByTestId('wsp-mode-yaml').click()
  await expect(page.getByTestId('wsp-yaml')).toBeVisible()
})
