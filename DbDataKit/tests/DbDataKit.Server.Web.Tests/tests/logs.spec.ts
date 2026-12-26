import { expect, test, type Route } from '@playwright/test'
import { signInNewAdmin } from './people'
import { PRODUCT } from '../../../../Shared/web/shell/src/products'

// The Logs screen. The console's own log is the real one: an administrator keeps it for 30 days, which the console commits into logs.yml, and
// raises its level for 10 minutes and ends the raise. A Runner's log is
// mocked in the page (its operations are pinned by LogLevelsTests, LogBookTests and ConsoleLogsTests): a person was shown a failure's words and id,
// the administrator pastes them, finds the one entry with its exception, and reads the detail. Sorts after `first-run` and `identity-home`: it invites
// an administrator.
const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })

const id = '7f3a2c09d1e84b5f9a6c3e2d1b0a9f8e'
const shown = `The statement was not accepted by the server. [db 42703] (failure ${id})`
const RUNNER = { id: 'r-logs', name: 'Logs runner', url: 'https://runner-logs.example', product: PRODUCT.runner, version: '1', apiVersion: 1, reachable: true, ready: true, problem: null, joinedAt: '2026-12-24T09:00:00Z' }
const failed = { id: 412, at: '2026-12-24T09:05:00Z', level: 'error', category: 'DbDataRunner.Engine', event: 'Failure', message: `the run of orders failed (failure ${id})`,
  exception: 'Npgsql.PostgresException (0x80004005): 42703: column "regoin" does not exist', failure: id }
const detail = { id, at: '2026-12-24T09:05:00Z', where: 'the run of orders', words: 'The statement was not accepted by the server. [db 42703]', kind: 'Syntax', code: 'Catalog-Error',
  engine_message: 'column "regoin" does not exist', engine_code: '42703', exceptions: [{ type: 'Npgsql.PostgresException', message: '42703: column "regoin" does not exist', stack_trace: 'at Orders.Read()' }] }

test('an administrator finds a failure by the id a person was shown, and raises a log\'s level for 10 minutes', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Logs Tester', `logs-${Date.now()}-${Math.random().toString(36).slice(2, 8)}@example.com`)
  const searches: Record<string, unknown>[] = []
  await page.route('**/api/instances', (route) => route.request().method() === 'GET' ? json(route, [RUNNER]) : route.fallback())
  await page.route(`**/api/logs/${RUNNER.id}/search`, (route) => {
    const input = route.request().postDataJSON() as Record<string, unknown>
    searches.push(input)
    return input.failure === id ? json(route, { entries: [failed], total: 1, counts: [{ key: 'error', count: 1 }] }) : json(route, { entries: [], total: 0, counts: [] })
  })
  await page.route(`**/api/logs/${RUNNER.id}/failures/${id}`, (route) => json(route, detail))
  await page.route(`**/api/logs/${RUNNER.id}/levels`, (route) => json(route, { level: 'information', framework: ['Microsoft.', 'System.', 'Grpc.'], set: [] }))

  // the console's own log, as it is: a raise for 10 minutes shows with its end, and ends when asked
  await page.goto('/logs')
  await expect(page.getByTestId('logs-page')).toBeVisible()
  await expect(page.getByTestId('rail-logs')).toHaveClass(/\bactive\b/)
  await expect(page.getByTestId('logs-levels-file')).toContainText('The service writes information and up')
  await expect(page.getByTestId('logs-lasting')).toContainText('logs.yml')
  await page.getByTestId('logs-keep-level').selectOption('information')
  await page.getByTestId('logs-keep-days').fill('30')
  await page.getByTestId('logs-keep-go').click()
  await expect(page.getByTestId('logs-lasting')).toContainText('information and up for 30 days, in logs.yml')
  await page.getByTestId('logs-set-level').selectOption('debug')
  await page.getByTestId('logs-set-for').selectOption('10m')
  await page.getByTestId('logs-set-go').click()
  const raise = page.getByTestId('logs-level-row')
  await expect(raise).toHaveCount(1)
  await expect(raise).toContainText('The whole service')
  await expect(raise.getByTestId('logs-level-value')).toHaveText('debug')
  await raise.getByTestId('logs-level-end').click()
  await expect(page.getByTestId('logs-level-row')).toHaveCount(0)
  // its log answers a search: the total is there whatever it holds
  await page.getByTestId('logs-search').click()
  await expect(page.getByTestId('logs-total')).toContainText(/\d+ entr/)

  // the Runner's log: the words a person was shown find the failure's one entry, whenever it was
  await page.getByTestId('logs-service').selectOption(RUNNER.id)
  await page.getByTestId('logs-failure').fill(shown)
  await page.getByTestId('logs-search').click()
  await expect(page.getByTestId('logs-total')).toHaveText('1 entry')
  expect(searches.at(-1)).toMatchObject({ failure: id })
  expect(searches.at(-1)).not.toHaveProperty('from')
  const entry = page.getByTestId('logs-entry')
  await expect(entry).toHaveCount(1)
  await expect(entry).toHaveAttribute('data-failure', id)
  await entry.getByTestId('logs-entry-open').click()
  await expect(entry.getByTestId('logs-entry-exception')).toContainText('column "regoin" does not exist')
  await entry.getByTestId('failure-detail-show').click()
  await expect(entry.getByTestId('failure-detail-engine-message')).toHaveText('column "regoin" does not exist')
  await expect(entry.getByTestId('failure-detail-engine-code')).toHaveText('42703')
})
