import { expect, test, type APIRequestContext, type Page } from '@playwright/test'
import path from 'node:path'
import { publishRunner, runnerServer } from '../playwright.config'
import { signInNewAdmin } from './people'
import { publishThroughConsole } from './runner-publish'

// A task's schedule on the runner's own screens. The sample package of the runner's tests is published to the runner of `runner-publish.spec.ts` (the same fixture); its task `ok` is scheduled every hour. The story opens the task's details, reads
// where its schedule stands, and runs the task now with an input after a line that is not one is named. It signs in a new administrator, so it sorts after identity-home; it shares its runner with `runner-publish.spec.ts` and finds it joined to the console.
const runnerName = publishRunner.name
const task = (page: Page, key: string) => page.locator(`[data-testid="runner-task"][data-task="${key}"]`)

async function instanceId(request: APIRequestContext): Promise<string | null> {
  return ((await (await request.get('/api/instances')).json()) as { id: string; name: string }[]).find((i) => i.name === runnerName)?.id ?? null
}

test('a task shows where its schedule stands and runs now with an input', async ({ page, context, baseURL }) => {
  const request = context.request
  test.setTimeout(240_000)
  await signInNewAdmin(page, context, baseURL!, 'Scheduler One', `runner-schedule-${Date.now()}@example.com`)

  // the runner joined the console at its start
  await expect.poll(() => instanceId(request), { timeout: 60_000, message: `the console does not list ${runnerName}` }).not.toBeNull()
  const id = (await instanceId(request))!

  // the sample package, served at once on the channel `dev`
  await publishThroughConsole(request, id, path.join(runnerServer.manifests, 'v1.yaml'), runnerServer.package, 'dev', 'serve')

  await page.goto(`/servers/${id}`)
  await expect(page.getByTestId('runner-tasks-page')).toBeVisible()
  const ok = task(page, 'sample/dev/ok')
  await expect(ok).toBeVisible({ timeout: 60_000 })

  // ---- the details: where the schedule stands
  await ok.getByTestId('runner-task-details').click()
  const panel = ok.getByTestId('runner-task-panel')
  await expect(panel.getByTestId('runner-task-position')).toContainText('running', { timeout: 30_000 })

  // ---- run now with an input: a line that is not name=value is named and nothing is sent; then the run is queued and ends
  await panel.getByTestId('runner-task-inputs').fill('oops')
  await expect(panel.getByTestId('runner-task-run-with-inputs')).toBeDisabled()
  await expect(panel.getByTestId('runner-task-inputs-why')).toContainText('is not name=value')
  await panel.getByTestId('runner-task-inputs').fill('note=hello')
  // the runner refuses a run now while the task is queued or running (409 "queued or running already"): the run its own schedule queued when the package was served may still be going on a slow machine, so wait until
  // nothing is queued or running (the panel polls every five seconds), and let a refusal show its words if it comes anyway
  await expect(panel.getByTestId('runner-task-position')).toContainText('0 running, 0 waiting', { timeout: 60_000 })
  await panel.getByTestId('runner-task-run-with-inputs').click()
  await expect(panel.getByTestId('runner-task-run-queued').or(panel.getByRole('alert')).first()).toContainText('queued', { timeout: 30_000 })
  // the run ends; how it ends is the job's: the sample task `ok` declares no input, so a real runner may end a run that was given one as Failed (seen in CI), and the story is about the queue and the screen
  await expect(ok.getByTestId('runner-task-last')).toContainText(/Succeeded|Failed/, { timeout: 60_000 })
})
