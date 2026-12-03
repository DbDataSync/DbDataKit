import { expect, test } from '@playwright/test'
import { signInNewAdmin } from './people'
import { RUNNER, SERVER, mockWorkspace } from './workspace-fake'

// The Seeds tab of a store project: a seed is added for an entity of the model, its rows are previewed as a deploy would run them, and the dry run of the
// model's deploy on a Runner shows what each seed would insert, update and delete in the channel. The Workspace server and the console's deploy and runs are
// answered in the page (`workspace-fake.ts`: the `seeds` route in the shape the Workspace answers it, the deploy's report in the shape the task records it);
// the real runs are `WorkspaceSeedsTests` and `StoreSeedsDeployTests`. The grid's own editing is `workspace-table-file.spec.ts`. It signs in a new
// administrator, so its name sorts after `first-run` and `identity-home`.
test.setTimeout(120_000)

const PROJECT = 'mdm'
const MODEL = [
  'schemaVersion: 2', 'name: mdm', 'storage: {connection: mdm_sql}', 'entities:',
  '  territory:', '    key: [code]', '    attributes:', '      code: {type: VARCHAR(10), required: true}', '      name: {type: VARCHAR(100), required: true}',
  '  customer:', '    key: [id]', '    attributes:', '      id: {type: INT, required: true}', '      name: {type: VARCHAR(100)}', '',
].join('\n')

test('a seed is added on the Seeds tab, previewed, and the dry run of the deploy shows the rows it would insert', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Store Seeds', `store-seeds-${Date.now()}@example.com`)
  const fake = await mockWorkspace(page)

  await page.goto(`/servers/${SERVER}`)
  await page.getByTestId('ws-new-project-open').click()
  await page.getByTestId('ws-new-project-id').fill(PROJECT)
  await page.getByTestId('ws-new-project-kind').selectOption('store')
  await page.getByTestId('ws-new-project-create').click()
  await page.getByTestId(`ws-new-name-${PROJECT}`).fill('seeds')
  await page.getByTestId(`ws-new-create-${PROJECT}`).click()
  const listed = page.locator('[data-testid="ws-workspace"][data-workspace$="-seeds"]')
  await expect(listed).toBeVisible()
  const files = fake.files(PROJECT, 'seeds')!
  files.set(`models/${PROJECT}.yaml`, MODEL)
  await page.getByTestId(`ws-open-${await listed.getAttribute('data-workspace')}`).click()
  await page.getByTestId('wsp-tab-seeds').click()

  // no seed yet: the form offers the entities of the model
  await expect(page.getByTestId('wsp-seeds-none')).toBeVisible()
  await expect(page.getByTestId('wsp-seed-add-table').locator('option')).toHaveText(['mdm.customer', 'mdm.territory'])
  await page.getByTestId('wsp-seed-add-table').selectOption('mdm.territory')
  await page.getByTestId('wsp-seed-add-create').click()

  // the seed's file is in the draft with the entity's columns, and opens in Files' grid above the tab
  await expect.poll(() => files.get('seeds/mdm/territory.yaml')).toBe('columns: [code, name]\nrows: []\n')
  await expect(page.getByTestId('wsp-table-file')).toBeVisible()
  await expect(page.locator('[data-testid="wsp-seed"][data-table="mdm.territory"]')).toBeVisible()
  await expect(page.getByTestId('wsp-seed-add-table').locator('option')).toHaveText(['mdm.customer'])

  // its rows, as the grid saves them, previewed as a deploy runs them
  files.set('seeds/mdm/territory.yaml', 'columns: [code, name]\nrows:\n  - [NA, North America]\n  - [EU, Europe]\n')
  await page.getByTestId('wsp-seeds-preview').click()
  const seed = page.locator('[data-testid="wsp-seed"][data-table="mdm.territory"]')
  await expect(seed.getByTestId('wsp-seed-summary')).toContainText('2 rows, key code')
  await expect(seed.getByTestId('wsp-seed-summary')).toContainText('at most 50% of its rows (the default)')
  await expect(seed.getByTestId('wsp-seed-row')).toHaveCount(2)
  await expect(seed.getByTestId('wsp-seed-row').first()).toContainText('Europe')

  // the deploy's dry run on the Runner's channel: the tables would be created and both rows inserted; nothing is written
  await expect(page.getByTestId('wsp-deploy-connection')).toHaveValue('mdm_sql')
  await page.getByTestId('wsp-deploy-channel').fill('dev')
  await page.getByTestId('wsp-deploy-dry').click()
  const planned = page.locator('[data-testid="wsp-deploy-seed"][data-table="mdm.territory"]')
  await expect(planned).toBeVisible({ timeout: 30_000 })
  await expect(planned).toHaveAttribute('data-inserted', '2')
  await expect(planned).toHaveAttribute('data-updated', '0')
  await expect(planned).toHaveAttribute('data-deleted', '0')
  await expect(page.getByTestId('wsp-deploy-result')).toHaveAttribute('data-dry', 'true')
  expect(fake.published.map((p) => [p.body.target, p.body.channel, p.body.model])).toEqual([[RUNNER, 'dev', PROJECT]])
  expect(fake.runs.map((r) => [r.task, r.inputs.dry_run])).toEqual([['deploy', 'true']])
})
