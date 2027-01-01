import { expect, test, type APIRequestContext } from '@playwright/test'
import path from 'node:path'
import { publishRunner, runnerServer } from '../playwright.config'
import { signInNewAdmin } from './people'
import { publishThroughConsole } from './runner-publish'

// A run recorded on the runner's own screens, and the review a person reads before a recording goes into a draft (Design: docs/integrations.md#recordings-of-a-run). The sample package of the runner's tests is published
// to the runner of `runner-publish.spec.ts` (the same fixture as `runner-schedule.spec.ts`), and its task `ok` is run with recording on. The task opens no HTTP slot, so the run keeps no recording of its own: the run's recordings, the
// file, the version's note that names a Workspace draft and the Workspace's two calls are answered in the page (`page.route`). The file names the channel `prod`, so the review carries the production warning. The runner's and the
// Workspace's sides are proved by `RunRecordingApiTests` and `WorkspaceRecordingTests`, the screens' by the vitest of `RunRecordings` and `RecordingReview`.
// It signs in a new administrator, so it sorts after identity-home.
const runnerName = publishRunner.name

async function instanceId(request: APIRequestContext): Promise<string | null> {
  return ((await (await request.get('/api/instances')).json()) as { id: string; name: string }[]).find((i) => i.name === runnerName)?.id ?? null
}

const file = JSON.stringify({
  schema: 'http-recording/1',
  endpoint: 'https://api.supplier.example/v1/',
  channel: 'prod',
  entries: [
    { request: { method: 'GET', url: 'https://api.supplier.example/v1/orders?page=1' }, response: { status: 200, headers: { 'Content-Type': 'application/json', 'X-Account': '***' }, json: { orders: [{ id: 1 }], next: 2 } } },
    { request: { method: 'GET', url: 'https://api.supplier.example/v1/orders?page=2' }, response: { status: 200, headers: { 'Content-Type': 'application/json' }, json: { orders: [] } } },
  ],
}, null, 2)

test('a recorded run\'s recording is reviewed, request by request, before it is added to the draft\'s tests', async ({ page, context, baseURL }) => {
  const request = context.request
  test.setTimeout(240_000)
  await signInNewAdmin(page, context, baseURL!, 'Recorder One', `runner-recordings-${Date.now()}@example.com`)
  await expect.poll(() => instanceId(request), { timeout: 60_000, message: `the console does not list ${runnerName}` }).not.toBeNull()
  const id = (await instanceId(request))!
  await publishThroughConsole(request, id, path.join(runnerServer.manifests, 'v1.yaml'), runnerServer.package, 'dev', 'serve')

  // ---- the run, with recording on: outside production the panel shows no warning
  await page.goto(`/servers/${id}`)
  const ok = page.locator('[data-testid="runner-task"][data-task="sample/dev/ok"]')
  await expect(ok).toBeVisible({ timeout: 60_000 })
  await ok.getByTestId('runner-task-details').click()
  const panel = ok.getByTestId('runner-task-panel')
  await expect(panel.getByTestId('runner-task-position')).toContainText('0 running, 0 waiting', { timeout: 60_000 })
  await panel.getByTestId('runner-task-record-http').check()
  await expect(panel.getByTestId('runner-task-record-http-production')).toHaveCount(0)
  await panel.getByTestId('runner-task-run-with-inputs').click()
  await expect(panel.getByTestId('runner-task-run-queued').or(panel.getByRole('alert')).first()).toContainText('queued', { timeout: 30_000 })
  await expect(ok.getByTestId('runner-task-last')).toContainText(/Succeeded|Failed/, { timeout: 60_000 })

  // ---- what the page is told: one recorded slot, its file, a version that names a draft, and the Workspace's limit and add
  const added: { path: string; content: string }[] = []
  await page.route(`**/relay/${id}/api/v1/runs/*/http-recordings`, (route) => route.fulfill({ json: { run: 'r', recordings: [{ slot: 'supplier', connection: 'supplier-api', entries: 2, size: file.length, stopped: null, recorded: '2026-12-26T10:00:00Z' }] } }))
  await page.route(`**/relay/${id}/api/v1/runs/*/http-recordings/supplier`, (route) => route.fulfill({ body: file, contentType: 'application/json' }))
  // any package's definition: the runner of this fixture serves other stories' packages too, whose runs may list first
  await page.route(`**/relay/${id}/api/v1/definitions/integration/*`, async (route) => {
    const real = await (await route.fetch()).json() as { versions: { note: string | null }[] }
    for (const v of real.versions) v.note = `${v.note ?? ''} [workspace:ws-1/orders/orders/ben-supplier]`
    await route.fulfill({ json: real })
  })
  await page.route('**/relay/ws-1/api/v1/workspaces/orders/drafts/ben-supplier/projects/orders/files', (route) => route.fulfill({ json: { files: [], max_file_bytes: 1048576 } }))
  await page.route('**/relay/ws-1/api/v1/workspaces/orders/drafts/ben-supplier/projects/orders/recordings', async (route) => {
    added.push(route.request().postDataJSON() as { path: string; content: string })
    await route.fulfill({ status: 201, json: { path: 'tests/recordings/supplier.json', created: true, size: file.length } })
  })

  // ---- the run's detail: Add is not offered until the recording is reviewed
  // a fresh load, so the definition the task panel read before the routes above is not served from the page's cache
  await page.reload()
  await page.getByTestId('rail-runs').click()
  await page.getByTestId('runner-run').filter({ hasText: /^sample/ }).filter({ hasText: 'ok' }).first().click()
  const recordings = page.getByTestId('runner-run-recordings')
  await expect(recordings.getByTestId('runner-run-recording')).toContainText('2 requests')
  await expect(recordings.getByTestId('runner-run-recording-add')).toHaveCount(0)
  await recordings.getByTestId('runner-run-recording-review').click()

  const review = recordings.getByTestId('recording-review')
  await expect(review.getByTestId('recording-review-exchange')).toHaveCount(2)
  await expect(review.getByTestId('recording-review-production')).toContainText('production\'s data')
  await expect(review.getByTestId('recording-review-secret')).toHaveCount(1)
  await expect(review.getByTestId('recording-review-request').first()).toContainText('orders?page=1')
  await review.getByTestId('runner-run-recording-add').click()
  await expect(recordings.getByTestId('runner-run-recording-added')).toContainText('not committed')
  expect(added).toEqual([{ path: 'tests/recordings/supplier.json', content: file }])
})
