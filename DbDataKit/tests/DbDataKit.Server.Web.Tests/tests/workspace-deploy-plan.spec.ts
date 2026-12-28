import { expect, test } from '@playwright/test'
import { signInNewAdmin } from './people'
import { RUNNER, SERVER, mockWorkspace } from './workspace-fake'

// The deploy plan of a Build draft (docs/publishing.md, "A Build project's deploy plan"): made on the Runner from the deployed build, its questions answered on the screen, the answers kept in the draft and the plan
// made again with them. The Workspace server and the console's deploy and runs are answered in the page (`workspace-fake.ts`); the real task is BuildOperationsOnRunnerTests and the conformance suite.
// It signs in a new administrator, so its name sorts after `first-run` and `identity-home` (ci-lessons).
test.setTimeout(120_000)

test('a plan with a question about a renamed column is answered on the screen and made again with no question left', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Workspace Plan', `workspace-plan-${Date.now()}@example.com`)
  const fake = await mockWorkspace(page, { operations: true })

  await page.goto(`/servers/${SERVER}`)
  await expect(page.getByTestId('ws-projects')).toBeVisible()
  await page.getByTestId('ws-new-project-open').click()
  await page.getByTestId('ws-new-project-id').fill('sales')
  await page.getByTestId('ws-new-project-kind').selectOption('build')
  await page.getByTestId('ws-new-project-create').click()
  await page.getByTestId('ws-new-name-sales').fill('rename')
  await page.getByTestId('ws-new-create-sales').click()
  const listed = page.locator('[data-testid="ws-workspace"][data-workspace$="-rename"]')
  await expect(listed).toBeVisible()
  const draft = (await listed.getAttribute('data-workspace'))!
  fake.files('sales', 'rename')!.set('connections/sqlserver.yaml', 'engine: sqlserver\n')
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

  // the plan asks about the renamed column: nothing is chosen, and it cannot be answered until something is
  await page.getByTestId('wsp-tab-models').click()
  await page.getByTestId('wsp-plan-make').click()
  const question = page.getByTestId('wsp-plan-question')
  await expect(question).toContainText('Column amount of marts.fct_sales is gone and total is new.')
  await expect(question).toContainText('Its data is kept.')
  await expect(question.locator('input[type=radio]:checked')).toHaveCount(0)
  await expect(page.getByTestId('wsp-plan-answer')).toBeDisabled()

  // the proposal is taken by a click, and the answers are kept in the draft
  await question.getByTestId('wsp-plan-take-proposal').click()
  await expect(question.getByTestId('wsp-plan-value')).toHaveValue('total')
  await page.getByTestId('wsp-plan-answer').click()
  await expect(page.getByTestId('wsp-plan-id')).toHaveText('2026-11-11-0a1b2c3d')
  await expect(page.getByTestId('wsp-plan-questions')).toHaveCount(0)
  await expect(page.getByTestId('wsp-plan-step')).toContainText('Rename column amount to total')
  expect(fake.files('sales', 'rename')!.get('answers/sqlserver.yml')).toBe('answers:\n  - id: Q-rename-marts.fct_sales.amount\n    choice: rename_to\n    value: total\n')
  expect(fake.runs.filter((r) => r.task === 'deploy_plan')).toHaveLength(2)
  expect(fake.runs.at(-1)!.inputs).toMatchObject({ connection: 'sqlserver', answers: expect.stringContaining('choice: rename_to') })
  expect(fake.workspaceRuns).toEqual([])
})
