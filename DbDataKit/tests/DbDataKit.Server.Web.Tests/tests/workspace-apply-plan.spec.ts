import { expect, test } from '@playwright/test'
import { signInNewAdmin } from './people'
import { RUNNER, SERVER, mockWorkspace } from './workspace-fake'

// A Build plan applied from the Runs tab (docs/publishing.md, "A Build plan that drops a column a Gateway serves"): Apply waits for the plan's dry run; the console refuses the apply before it is queued when the plan drops a column a
// consumer on a linked Gateway reads, the tab names the consumer and its Gateway, and Allow adds it to the consumers allowed by name. The Workspace server and the console's deploy and runs are answered in the page
// (`workspace-fake.ts`); the console's own check is ConsoleDeployTests. It signs in a new administrator, so its name sorts after `first-run` and `identity-home` (ci-lessons).
test.setTimeout(120_000)

test('a plan that drops a column a linked Gateway serves is refused naming the consumer, and runs once the consumer is allowed by name', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Workspace Apply', `workspace-apply-${Date.now()}@example.com`)
  const fake = await mockWorkspace(page, { operations: true })

  await page.goto(`/servers/${SERVER}`)
  await expect(page.getByTestId('ws-projects')).toBeVisible()
  await page.getByTestId('ws-new-project-open').click()
  await page.getByTestId('ws-new-project-id').fill('sales')
  await page.getByTestId('ws-new-project-kind').selectOption('build')
  await page.getByTestId('ws-new-project-create').click()
  await page.getByTestId('ws-new-name-sales').fill('drop')
  await page.getByTestId('ws-new-create-sales').click()
  const listed = page.locator('[data-testid="ws-workspace"][data-workspace$="-drop"]')
  await expect(listed).toBeVisible()
  const draft = (await listed.getAttribute('data-workspace'))!
  fake.files('sales', 'drop')!.set('connections/sqlserver.yaml', 'engine: sqlserver\n')
  await page.getByTestId(`ws-open-${draft}`).click()
  await expect(page.getByTestId('wsp-page')).toBeVisible()

  // published to the Runner: the build's refresh package and its operations package
  await page.getByTestId('wsp-nav-files').click()
  await page.getByTestId('wsp-tab-builds').click()
  await page.getByTestId('wsp-build').click()
  const built = page.locator('[data-testid="wsp-build-detail"][data-status="succeeded"]')
  await expect(built).toBeVisible({ timeout: 15_000 })
  await built.getByTestId('wsp-publish-target').selectOption(RUNNER)
  await built.getByTestId('wsp-publish-channel').fill('dev')
  await built.getByTestId('wsp-publish-bind').fill('sqlserver=dw')
  await built.getByTestId('wsp-publish').click()
  await expect(built.getByTestId('wsp-published')).toHaveAttribute('data-version', '1')

  // the plan on the Runs tab: Apply waits for its dry run
  await page.getByTestId('wsp-tab-runs').click()
  const apply = page.locator('[data-testid="wsp-runs-operation"][data-task="apply_plan"]')
  await apply.getByTestId('wsp-runs-operation-plan').fill('2026-12-29-0a1b2c3d')
  await apply.getByTestId('wsp-runs-operation-plan_text').fill('steps:\n  - ALTER TABLE sales.orders DROP COLUMN region\n')
  await expect(apply.getByTestId('wsp-runs-why')).toContainText('Run the dry run first')
  await apply.getByTestId('wsp-runs-operation-dry-run').click()
  await expect(page.getByTestId('wsp-runs-result')).toHaveAttribute('data-outcome', 'succeeded', { timeout: 15_000 })
  const dryRun = fake.runs.at(-1)!
  expect(dryRun).toMatchObject({ task: 'apply_plan', dryRun: true })

  // approved and applied: the console refuses it before it is queued, and the tab names the consumer and its Gateway
  await apply.getByTestId('wsp-runs-operation-approve').check()
  await apply.getByTestId('wsp-runs-operation-run').click()
  const consumer = apply.locator('[data-testid="wsp-runs-consumer"][data-allow="sales@test"]')
  await expect(consumer).toContainText('the dashboard \'sales\' in channel test, published on Edge gateway')
  expect(fake.refusedApplies).toHaveLength(1)
  expect(fake.runs.filter((r) => r.task === 'apply_plan' && !r.dryRun)).toHaveLength(0)

  // allowed by name, with no new dry run: the apply runs, naming the same dry run and the consumer allowed
  await consumer.getByTestId('wsp-runs-consumer-allow').click()
  await expect(apply.getByTestId('wsp-runs-operation-allow_consumers')).toHaveValue('sales@test')
  await apply.getByTestId('wsp-runs-operation-run').click()
  await expect(page.getByTestId('wsp-runs-result')).toHaveAttribute('data-outcome', 'succeeded', { timeout: 15_000 })
  const applied = fake.runs.at(-1)!
  expect(applied).toMatchObject({ task: 'apply_plan', dryRun: false, inputs: { allow_consumers: 'sales@test', plan: '2026-12-29-0a1b2c3d' } })
  expect(applied.checkedRun).toBe(fake.refusedApplies[0]!.checkedRun)
  expect(applied.checkedRun).toMatch(/^6f1c0f1e-/)
  expect(fake.workspaceRuns).toEqual([])
})
