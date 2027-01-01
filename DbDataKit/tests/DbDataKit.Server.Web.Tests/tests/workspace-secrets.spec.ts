import { expect, test, type Route } from '@playwright/test'
import { signInNewAdmin } from './people'
import { RUNNER, SERVER, mockWorkspace } from './workspace-fake'
import { PRODUCT } from '../../../../Shared/web/shell/src/products'

// The Secrets tab of a draft (DbDataWorkspace/README.md, "The secrets of a project's connections"): a sync project with three references, deployed to the
// Runner `plant` in prod, shows each reference with where the deploy bound it and whether the Runner holds it, read from the Runner through the console.
// The Workspace server is mocked in the page (`workspace-fake.ts`); the console's record of the deploy and the Runner's overview are answered here in the
// shapes `DeploysController` and `RunnerSecretsApi` answer. It signs in a new administrator, so its name sorts after `first-run` and `identity-home` (ci-lessons).
test.setTimeout(120_000)

const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })

test('a project with three references shows each with its binding on the Runner and whether the Runner holds it', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Project Secrets', `project-secrets-${Date.now()}@example.com`)
  const overviews: string[] = []
  // the template's two passwords, and an SFTP key the Runner reads from its environment
  await mockWorkspace(page, { syncFiles: { 'config/connections/files.yaml': 'schema: connection/2\nkind: sftp\nname: files\nsign_in: { method: key, key_secret: "env:SFTP_KEY" }\n' } })
  await page.route((url) => url.pathname === '/api/deploys', (route) => route.request().method() === 'GET'
    ? json(route, { deploys: [{
      id: 'deploy-9', workspace_server: SERVER, workspace: 'plant', project: 'plant', draft: 'any', build: 'b-9', item: 'package', kind: 'sync', target: RUNNER, target_name: RUNNER, product: 'runner', route: 'package',
      name: 'plant', channel: 'prod', version: 3, mode: 'serve', signature: 'verified', deployed_by: 'ana', deployed_at: '2026-12-01T10:00:00Z', outcome: 'ok', error: null, tasks: ['orders'],
    }] })
    : route.fallback())
  await page.route(`**/relay/${RUNNER}/api/v1/secrets/overview`, (route) => {
    overviews.push(route.request().url())
    return json(route, {
      product: PRODUCT.runner, provider: 'runner-store',
      secrets: [{ name: 'dbdatakit:sync:connection:source-db', reference: 'secret:dbdatakit:sync:connection:source-db', updated: '2026-11-30T09:00:00Z', used_by: ['plant/orders'] }],
      references: [
        { reference: 'secret:dbdatakit:sync:connection:source-db', kind: 'secret', status: 'present', used_by: ['plant/orders'] },
        { reference: 'secret:dbdatakit:sync:connection:target-db', kind: 'secret', status: 'missing', used_by: ['plant/orders'] },
        { reference: 'env:SFTP_KEY', kind: 'env', status: 'outside', used_by: ['plant/orders'] },
      ],
      missing: ['secret:dbdatakit:sync:connection:target-db'], unused: [],
    })
  })

  await page.goto(`/servers/${SERVER}`)
  await expect(page.getByTestId('ws-projects')).toBeVisible()
  await page.getByTestId('ws-new-project-open').click()
  await page.getByTestId('ws-new-project-id').fill('plant')
  await page.getByTestId('ws-new-project-kind').selectOption('sync')
  await page.getByTestId('ws-new-project-create').click()
  await page.getByTestId('ws-new-name-plant').fill('secrets')
  await page.getByTestId('ws-new-create-plant').click()
  const listed = page.locator('[data-testid="ws-workspace"][data-workspace$="-secrets"]')
  await expect(listed).toBeVisible()
  await page.getByTestId(`ws-open-${await listed.getAttribute('data-workspace')}`).click()
  await expect(page.getByTestId('wsp-page')).toBeVisible()
  await page.getByTestId('wsp-nav-files').click()
  await page.getByTestId('wsp-tab-secrets').click()

  const rows = page.getByTestId('wsp-secret')
  await expect(rows).toHaveCount(3)
  const row = (reference: string) => page.locator(`[data-testid="wsp-secret"][data-reference="${reference}"]`)
  await expect(row('secret:dbdatakit:sync:connection:target-db')).toHaveAttribute('data-state', 'missing')
  await expect(row('secret:dbdatakit:sync:connection:target-db').getByTestId('wsp-secret-binding')).toHaveText('plant, plant in prod: bound for plant/orders; missing on the Runner')
  await expect(row('env:SFTP_KEY')).toHaveAttribute('data-state', 'outside')
  await expect(row('env:SFTP_KEY').getByTestId('wsp-secret-places')).toContainText('config/connections/files.yaml:4')
  await expect(row('secret:dbdatakit:sync:connection:source-db')).toHaveAttribute('data-state', 'present')
  await expect(row('secret:dbdatakit:sync:connection:source-db').getByTestId('wsp-secret-binding')).toHaveText('plant, plant in prod: bound for plant/orders; held by the Runner')
  // the missing one first, as the page puts what needs somebody first
  await expect(rows.first()).toHaveAttribute('data-reference', 'secret:dbdatakit:sync:connection:target-db')
  expect(overviews.length).toBeGreaterThan(0)
})
