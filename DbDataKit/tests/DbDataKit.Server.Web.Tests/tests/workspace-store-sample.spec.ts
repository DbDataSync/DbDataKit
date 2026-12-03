import { expect, test, type Page } from '@playwright/test'
import { signInNewAdmin } from './people'
import { SERVER, mockWorkspace } from './workspace-fake'

// The Sample tab of a store project: a two-entity model, one entity with a table file and one without, sampled with a seed; the same seed shows the same rows,
// another seed other generated rows. The Workspace server is faked in the page (`workspace-fake.ts`, which answers `store-sample` in the shape
// `dbdatastore project sample` gives through the Workspace); the real command is `StoreSampleCommandTests`, the real route `WorkspaceStoreSampleTests`.
// It signs in a new administrator, so its name sorts after `first-run` and `identity-home`.
test.setTimeout(120_000)

const PROJECT = 'mdm'
const MODEL = [
  'schemaVersion: 2', 'name: mdm', 'storage: {connection: mdm_sql}', 'entities:',
  '  territory:', '    key: [code]', '    attributes:', '      code: {type: VARCHAR(10), required: true}', '      name: {type: VARCHAR(100), required: true}',
  '  customer:', '    key: [id]', '    attributes:', '      id: {type: INT, required: true}', '      name: {type: VARCHAR(100)}', '      territory: {type: VARCHAR(10)}', '',
].join('\n')

/** Each entity's rows as the grid shows them, by its table. */
async function shown(page: Page): Promise<Record<string, string[]>> {
  const result: Record<string, string[]> = {}
  for (const section of await page.getByTestId('wsp-sample-entity').all()) {
    result[(await section.getAttribute('data-table'))!] = await section.getByTestId('wsp-sample-row').allInnerTexts()
  }
  return result
}

async function sample(page: Page, seed: string) {
  await page.getByTestId('wsp-sample-seed').fill(seed)
  await page.getByTestId('wsp-sample-run').click()
  await expect(page.getByTestId('wsp-sample-result')).toHaveAttribute('data-seed', seed)
  return shown(page)
}

test('Sample shows each entity of a two-entity model, and the same seed shows the same rows', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Store Sample', `store-sample-${Date.now()}@example.com`)
  const fake = await mockWorkspace(page)

  await page.goto(`/servers/${SERVER}`)
  await page.getByTestId('ws-new-project-open').click()
  await page.getByTestId('ws-new-project-id').fill(PROJECT)
  await page.getByTestId('ws-new-project-kind').selectOption('store')
  await page.getByTestId('ws-new-project-create').click()
  await page.getByTestId(`ws-new-name-${PROJECT}`).fill('sample')
  await page.getByTestId(`ws-new-create-${PROJECT}`).click()
  const listed = page.locator('[data-testid="ws-workspace"][data-workspace$="-sample"]')
  await expect(listed).toBeVisible()
  // the draft's model has two entities, and territory's rows are a table file
  const files = fake.files(PROJECT, 'sample')!
  files.delete(`models/${PROJECT}.yaml`)
  files.set('models/mdm.yaml', MODEL)
  files.set('samples/mdm/territory.yaml', 'columns: [code, name]\nrows:\n  - [EU, Europe]\n  - [NA, North America]\n')
  await page.getByTestId(`ws-open-${await listed.getAttribute('data-workspace')}`).click()
  await page.getByTestId('wsp-tab-sample').click()

  await page.getByTestId('wsp-sample-scale').fill('20')
  const first = await sample(page, '7')
  expect(Object.keys(first)).toEqual(['mdm.territory', 'mdm.customer'])
  expect(first['mdm.territory']).toHaveLength(2)
  expect(first['mdm.territory']![0]).toContain('Europe')
  await expect(page.locator('[data-testid="wsp-sample-entity"][data-table="mdm.territory"]')).toContainText('from samples/mdm/territory.yaml')
  await expect(page.locator('[data-testid="wsp-sample-entity"][data-table="mdm.customer"]')).toContainText('20 rows, generated from its attributes')
  expect(first['mdm.customer']).toHaveLength(20)

  // another seed generates other rows for customer and keeps territory's file; the first seed again shows exactly the first rows
  const other = await sample(page, '8')
  expect(other['mdm.territory']).toEqual(first['mdm.territory'])
  expect(other['mdm.customer']).not.toEqual(first['mdm.customer'])
  expect(await sample(page, '7')).toEqual(first)
})
