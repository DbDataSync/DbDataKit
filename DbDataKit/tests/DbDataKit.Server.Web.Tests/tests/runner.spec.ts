import { expect, test, type APIRequestContext, type BrowserContext, type Page } from '@playwright/test'
import { execFileSync } from 'node:child_process'
import fs from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'
import pg from 'pg'
import { stateClientConfig } from '../e2e-state'
import { runnerServer, scratchDirectory } from '../playwright.config'
import { publishThroughConsole } from './runner-publish'
import { PRODUCT } from '../../../../Shared/web/shell/src/products'

// Plan 28a, R19: the console and a real runner. The console pairs with a `dbdatakit-runner` that serves the sample package, lists its instances (one of them gone) and tasks, runs a task from the browser, pauses and resumes it,
// lists the runs and shows one, shows the runner in the Monitoring page, and, when the administrator stages version 2 of the package through the console (which resets a progress value the task has moved: a loss), shows the staging with its loss list and activates it
// after the loss is confirmed. Each version is allowed to run unsandboxed by the administrator first: the sample is author code whose tasks are not written for hosted connections (Design: docs/integrations.md#how-a-package-runs). Everything is asked of the runner through the console's relay, as the signed-in administrator.
const repoRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../../../..')
const consoleDll = path.join(repoRoot, 'DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll')
const name = 'Runner e2e'
const goneHost = 'retired-box'

async function signInAsAdmin(page: Page, context: BrowserContext, baseURL: string) {
  const cdp = await context.newCDPSession(page)
  await cdp.send('WebAuthn.enable')
  await cdp.send('WebAuthn.addVirtualAuthenticator', {
    options: { protocol: 'ctap2', transport: 'internal', hasResidentKey: true, hasUserVerification: true, isUserVerified: true, automaticPresenceSimulation: true },
  })
  const made = execFileSync('dotnet', ['exec', consoleDll, 'user', 'invite', '--email', `runner-${Date.now()}-${Math.random().toString(36).slice(2, 8)}@example.com`, '--url', baseURL, '--repo', scratchDirectory], { encoding: 'utf8' })
  await page.goto(`/invite#${/\/invite#(\S+)/.exec(made)![1]}`)
  await page.getByTestId('invite-name-input').fill('Runner Tester')
  await page.getByTestId('invite-enrol-button').click()
  await expect(page.getByTestId('home-page')).toBeVisible()
}

async function instanceId(request: APIRequestContext): Promise<string> {
  const list = await (await request.get('/api/instances')).json() as { id: string; name: string }[]
  return list.find((i) => i.name === name)!.id
}

const task = (page: Page, key: string) => page.locator(`[data-testid="runner-task"][data-task="${key}"]`)

test('the console pairs with a runner, runs, pauses and resumes a task, shows a gone instance, and stages and activates a package version with a loss', async ({ page, context, baseURL }) => {
  const request = context.request
  test.setTimeout(240_000)
  await signInAsAdmin(page, context, baseURL!)

  // a runner of the group that is gone: its row says so (the row is what one leaves behind in the group's PostgreSQL state)
  const db = new pg.Client(stateClientConfig('runner'))
  await db.connect()
  try {
    const now = new Date().toISOString()
    await db.query('INSERT INTO dbdatakit_runner_main.instance (id, runner, host, version, started_at, heartbeat_at, state) VALUES ($1, $2, $3, $4, $5, $6, $7)',
      ['2d1f0f7a-0000-4000-8000-000000000001', PRODUCT.runner, goneHost, '0.1.0.0', now, now, 'Gone'])
  } finally { await db.end() }

  // ---- pair it like any server
  await page.goto('/instances')
  await page.getByTestId('pair-url-input').fill(runnerServer.url)
  await page.getByTestId('pair-code-input').fill(fs.readFileSync(path.join(scratchDirectory, 'runner-pairing-code.txt'), 'utf8').trim())
  await page.getByTestId('pair-name-input').fill(name)
  await page.getByTestId('pair-button').click()
  const row = page.getByTestId(`instance-row-${name}`)
  await expect(row.getByTestId('instance-status')).toHaveText('Ready', { timeout: 30_000 })
  const id = await instanceId(request)
  expect(((await (await request.get('/api/instances')).json()) as { id: string; product: string }[]).find((i) => i.id === id)!.product).toBe(PRODUCT.runner)

  // the sample package is author code whose tasks are not written for hosted connections, so a version runs only once an administrator allowed it to run unsandboxed. Version 1 is allowed before it is
  // published, with the call the Packages screen's "Allow unsandboxed" makes, so that the first run of `ok` (when the runner first sees it) is not refused; version 2 is allowed in dev on that screen below
  const allowed = await request.put(`/relay/${id}/api/v1/run-without-sandbox`, { data: { package: 'sample', channel: 'dev', version: 1, confirm: true, note: 'the runner story' } })
  expect(allowed.status(), await allowed.text()).toBe(200)

  // the administrator puts version 1 on the dev channel through the console and serves it at once (a package is owned by the client that created it: the console, which stages version 2 below)
  const publish = (version: string, mode: 'serve' | 'stage') => publishThroughConsole(request, id, path.join(runnerServer.manifests, version), runnerServer.package, 'dev', mode)
  expect((await publish('v1.yaml', 'serve')).version).toBe(1)
  await row.getByTestId('instance-open-link').click()

  // ---- the screen: the group's instances, live and gone
  await expect(page.getByTestId('runner-tasks-page')).toBeVisible()
  await expect(page.getByTestId('runner-instance')).toHaveCount(2)
  await expect(page.locator('[data-testid="runner-instance"][data-state="live"]')).toHaveCount(1)
  const gone = page.locator('[data-testid="runner-instance"][data-state="gone"]')
  await expect(gone).toContainText(goneHost)
  await expect(gone.getByTestId('runner-instance-state')).toContainText('Gone')
  const live = page.locator('[data-testid="runner-instance"][data-state="live"]')
  await expect(live.getByTestId('runner-instance-capabilities')).toContainText('network')
  await expect(live.getByTestId('runner-instance-labels')).toContainText('os:')

  // ---- the tasks of the package
  await expect(page.getByTestId('runner-task')).toHaveCount(2)
  const ok = task(page, 'sample/dev/ok')
  const tally = task(page, 'sample/dev/tally')
  // `ok` is scheduled every hour and runs once when the runner first sees it; `tally` has not run
  await expect(tally.getByTestId('runner-task-last')).toHaveText('No run yet')

  // run now, from the browser: twice for `tally`, so that its progress value `seen` has moved
  for (const times of [1, 2]) {
    await tally.getByTestId('runner-task-run').click()
    await expect(tally.getByTestId('runner-task-last')).toContainText('Succeeded', { timeout: 60_000 })
    await expect.poll(async () => (await (await request.get(`/relay/${id}/api/v1/runs?package=sample&task=tally&channel=dev&outcome=succeeded`)).json() as { runs: unknown[] }).runs.length, { timeout: 60_000 }).toBe(times)
  }
  await ok.getByTestId('runner-task-run').click()
  await expect(ok.getByTestId('runner-task-last')).toContainText('Succeeded', { timeout: 60_000 })

  // pause it, and resume it; the runner says it is held, and who held it
  await ok.getByTestId('runner-task-toggle').click()
  await expect(ok).toHaveAttribute('data-state', 'paused', { timeout: 30_000 })
  await expect(ok.getByTestId('runner-task-toggle')).toHaveText('Resume')
  await expect(ok.getByTestId('runner-task-note')).toContainText('Paused by Runner Tester')
  await ok.getByTestId('runner-task-toggle').click()
  await expect(ok).not.toHaveAttribute('data-state', 'paused', { timeout: 30_000 })
  await expect(ok.getByTestId('runner-task-toggle')).toHaveText('Pause')

  // ---- the runs, filtered, and one of them in detail
  await page.getByTestId('rail-runs').click()
  await expect(page.getByTestId('runner-runs-page')).toBeVisible()
  await expect.poll(() => page.getByTestId('runner-run').count()).toBeGreaterThanOrEqual(3)
  await page.getByTestId('runner-filter-outcome').selectOption('succeeded')
  await expect.poll(() => page.getByTestId('runner-run').count()).toBeGreaterThanOrEqual(3)
  await page.getByTestId('runner-filter-outcome').selectOption('failed')
  await expect(page.getByTestId('runner-no-runs')).toBeVisible()
  await page.getByTestId('runner-filter-outcome').selectOption('')
  await page.getByTestId('runner-filter-package').selectOption('sample')
  await page.getByTestId('runner-run').first().click()
  await expect(page.getByTestId('runner-run-detail')).toContainText('Succeeded')
  await expect(page.getByTestId('runner-run-package')).toContainText('sample v1')
  await expect(page.getByTestId('runner-run-detail')).toContainText('Unsandboxed (allowed): allowed by')
  await expect(page.getByTestId('runner-run-log-section')).toBeVisible()   // UI08: the run's output (or that it wrote none) is read through the relay
  await page.getByTestId('runner-run-close').click()

  // ---- the console's Monitoring page lists the runner's tasks and the runner that is gone
  await page.goto('/monitoring')
  await expect(page.locator('[data-testid="monitoring-row"][data-state="gone"]')).toContainText(`runner on ${goneHost}`, { timeout: 30_000 })
  await expect(page.getByTestId('monitoring-rows')).toContainText('sample/dev/tally')

  // ---- the administrator stages version 2: the package page shows it ready, with the loss, and activates it once the loss is confirmed
  const published = await publish('v2.yaml', 'stage')
  expect([published.name, published.mode, published.version]).toEqual(['sample', 'stage', 2])
  await page.goto(`/servers/${id}/packages`)
  await page.getByTestId('runner-package-link').click()
  const staging = page.getByTestId('runner-staging')
  await expect(staging).toBeVisible({ timeout: 30_000 })
  await expect(staging.getByTestId('runner-staging-state')).toHaveText('ready', { timeout: 60_000 })
  await expect(staging).toHaveAttribute('data-needs-confirmation', 'true')
  await expect(page.getByTestId('runner-staging-losses')).toContainText('seen')
  await expect(page.getByTestId('runner-channel-heads')).toContainText('v1 active')

  // version 2 waits for its own allowance: the administrator allows it on the Packages screen before activating it
  const v2 = page.locator('[data-testid="runner-version"][data-version="2"]')
  await expect(v2.getByTestId('runner-version-isolation')).toHaveAttribute('data-runs-as', 'waiting')
  await expect(page.locator('[data-testid="runner-version"][data-version="1"]').getByTestId('runner-version-isolation')).toHaveAttribute('data-runs-as', 'unsandboxed')
  await v2.getByTestId('runner-version-allow').click()
  const confirm = page.getByTestId('runner-confirm-dialog')
  await expect(confirm).toContainText('outside the sandbox')
  await confirm.getByTestId('runner-confirm-go').click()
  await expect(confirm).toBeHidden({ timeout: 30_000 })
  await expect(v2.getByTestId('runner-version-isolation')).toHaveAttribute('data-runs-as', 'unsandboxed', { timeout: 30_000 })
  await expect(v2.getByTestId('runner-version-isolation')).toContainText('allowed in dev by')

  await page.getByTestId('runner-activate').click()
  const dialog = page.getByTestId('runner-activate-dialog')
  await expect(dialog.getByTestId('runner-activate-loss').first()).toContainText('seen')
  // the losses are echoed, and the button waits for the confirmation of them
  await expect(dialog.getByTestId('runner-activate-go')).toBeDisabled()
  await dialog.getByTestId('runner-activate-confirm').check()
  await expect(dialog.getByTestId('runner-activate-go')).toBeEnabled()
  await dialog.getByTestId('runner-activate-go').click()
  await expect(dialog).toBeHidden({ timeout: 60_000 })
  await expect(page.getByTestId('runner-channel-heads')).toContainText('v2 active', { timeout: 30_000 })
  await expect(page.getByTestId('runner-channel-heads')).toContainText('v1 previous')
  await expect(page.getByTestId('runner-staging')).toHaveCount(0)

  // the tasks now run version 2
  await page.getByTestId('rail-tasks').click()
  await expect(task(page, 'sample/dev/tally')).toContainText('2', { timeout: 30_000 })

  // and only the listed calls of the runner are reachable through the relay (plan 33, "The relay to a runner"):
  // the artifact upload is listed (admin or publisher), so it reaches the runner, which refuses this body itself (400, not the relay's 403)
  expect((await request.put(`/relay/${id}/api/v1/artifacts/${'0'.repeat(64)}`, { data: 'x' })).status()).toBe(400)
  // a call that is not listed is refused by the relay, in its words, and never reaches the runner
  for (const [method, path] of [['PUT', 'api/v1/status'], ['DELETE', 'api/v1/artifacts/' + '0'.repeat(64)], ['POST', 'api/v1/artifacts/' + '0'.repeat(64)], ['PUT', 'api/v1/settings/other']] as const) {
    const refused = await request.fetch(`/relay/${id}/${path}`, { method, data: 'x' })
    expect(refused.status(), `${method} ${path}`).toBe(403)
    expect(await refused.text()).toContain('relays only its management calls')
  }
})
