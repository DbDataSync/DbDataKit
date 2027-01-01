import { expect, test, type BrowserContext, type Page } from '@playwright/test'
import { execFileSync } from 'node:child_process'
import fs from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'
import { scratchDirectory, workspaceServer } from '../playwright.config'
import { PRODUCT } from '../../../../Shared/web/shell/src/products'

// Plan 22a GP31: the console and a real Workspace server. A `dbdatakit-workspace` that joined the console at its start hosts the project `orders`, the Workspace screen lists its projects, an administrator makes a workspace in it (a git worktree on the
// server), sees it listed as theirs with its history ("made"), makes a second project from the screen, puts two projects in the workspace `sales`, adds a third there and removes it, opens the draft `ada-fix` of `sales` on one page listing both projects and commits
// a file of each in one commit, and abandons the workspace (asked twice), after which the history of the project says so. Everything is asked of the server through the
// console's relay, as the signed-in administrator. It invites an administrator, so it sorts after identity-home, which needs a console with no user.
const repoRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../../../..')
const consoleDll = path.join(repoRoot, 'DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll')
const name = workspaceServer.name

async function signInAsAdmin(page: Page, context: BrowserContext, baseURL: string) {
  const cdp = await context.newCDPSession(page)
  await cdp.send('WebAuthn.enable')
  await cdp.send('WebAuthn.addVirtualAuthenticator', {
    options: { protocol: 'ctap2', transport: 'internal', hasResidentKey: true, hasUserVerification: true, isUserVerified: true, automaticPresenceSimulation: true },
  })
  const made = execFileSync('dotnet', ['exec', consoleDll, 'user', 'invite', '--email', `workspace-${Date.now()}-${Math.random().toString(36).slice(2, 8)}@example.com`, '--url', baseURL, '--repo', scratchDirectory], { encoding: 'utf8' })
  await page.goto(`/invite#${/\/invite#(\S+)/.exec(made)![1]}`)
  await page.getByTestId('invite-name-input').fill('Workspace Tester')
  await page.getByTestId('invite-enrol-button').click()
  await expect(page.getByTestId('home-page')).toBeVisible()
}

test('the console lists a Workspace server that joined it, makes a workspace, reads its history, makes a project and abandons the workspace', async ({ page, context, baseURL }) => {
  test.setTimeout(120_000)
  await signInAsAdmin(page, context, baseURL!)

  // ---- it is listed like any server that joined
  await page.goto('/instances')
  const row = page.getByTestId(`instance-row-${name}`)
  await expect(row.getByTestId('instance-status')).toHaveText('Ready', { timeout: 30_000 })
  const list = await (await context.request.get('/api/instances')).json() as { name: string; product: string }[]
  expect(list.find((i) => i.name === name)!.product).toBe(PRODUCT.workspace)
  await row.getByTestId('instance-open-link').click()

  // ---- the screen: the project the server hosts, with no workspace yet
  await expect(page.getByTestId('ws-projects')).toBeVisible()
  const orders = page.locator(`[data-testid="ws-project"][data-project="${workspaceServer.project}"]`)
  await expect(orders).toBeVisible()
  await expect(page.getByTestId(`ws-empty-${workspaceServer.project}`)).toBeVisible()

  // ---- make a workspace: an invalid name is refused as you type, a good one is made and listed as the person's own
  const nameInput = page.getByTestId(`ws-new-name-${workspaceServer.project}`)
  const create = page.getByTestId(`ws-new-create-${workspaceServer.project}`)
  await expect(create).toBeDisabled()
  await nameInput.fill('Has Spaces')
  await expect(create).toBeDisabled()
  await expect(page.getByTestId(`ws-new-why-${workspaceServer.project}`)).toContainText('Lower-case')
  await nameInput.fill('new-orders')
  await expect(create).toBeEnabled()
  await create.click()
  const workspace = page.locator('[data-testid="ws-workspace"][data-workspace$="-new-orders"]')
  await expect(workspace).toBeVisible()
  await expect(workspace.getByTestId('ws-name')).toHaveText('new-orders')
  await expect(workspace.getByTestId('ws-owner')).toContainText('(you)')
  const id = (await workspace.getAttribute('data-workspace'))!
  // the worktree is on the server's disk
  expect(fs.existsSync(path.join(workspaceServer.directory, 'workspaces', workspaceServer.project, id, 'app.yaml'))).toBe(true)

  // the same name again is refused by the form before the server is asked
  await nameInput.fill('new-orders')
  await expect(create).toBeDisabled()
  await expect(page.getByTestId(`ws-new-why-${workspaceServer.project}`)).toContainText('already')
  await nameInput.fill('')

  // ---- its history says it was made
  await page.getByTestId(`ws-history-toggle-${id}`).click()
  await expect(page.locator(`[data-testid="ws-history-${id}"] [data-testid="ws-event"][data-kind="created"]`)).toHaveCount(1)

  // ---- a project is made from the screen (an administrator's)
  await page.getByTestId('ws-new-project-open').click()
  await page.getByTestId('ws-new-project-id').fill('billing')
  await page.getByTestId('ws-new-project-title').fill('Billing')
  await page.getByTestId('ws-new-project-create').click()
  await expect(page.locator('[data-testid="ws-project"][data-project="billing"]')).toBeVisible()
  expect(fs.existsSync(path.join(workspaceServer.directory, 'projects', 'billing', '.git'))).toBe(true)

  // ---- a project is put in a workspace by name and folder: one repository holds two projects, each in its own folder
  await page.getByTestId('ws-new-project-open').click()
  await page.getByTestId('ws-new-project-id').fill('models')
  await page.getByTestId('ws-new-project-workspace').fill('sales')
  await page.getByTestId('ws-new-project-path').fill('models')
  await page.getByTestId('ws-new-project-create').click()
  await expect(page.getByTestId('ws-project-place-sales-models')).toContainText('sales/models')
  await page.getByTestId('ws-new-project-open').click()
  await page.getByTestId('ws-new-project-id').fill('portal')
  await page.getByTestId('ws-new-project-workspace').fill('sales')
  await page.getByTestId('ws-new-project-path').fill('apps/portal')
  await page.getByTestId('ws-new-project-create').click()
  await expect(page.getByTestId('ws-project-place-sales-portal')).toContainText('sales/apps/portal')
  const salesRoot = path.join(workspaceServer.directory, 'projects', 'sales')
  const sales = fs.readFileSync(path.join(salesRoot, 'workspace.yaml'), 'utf8')
  expect(sales).toContain('models: {kind: app, path: models}')
  expect(sales).toContain('portal: {kind: app, path: apps/portal}')
  expect(fs.existsSync(path.join(salesRoot, 'apps', 'portal', 'app.yaml'))).toBe(true)

  // ---- the page groups projects by workspace; on the card of sales a project is added and removed (asked twice)
  const salesCard = page.locator('[data-testid="ws-card"][data-workspace="sales"]')
  await expect(salesCard.getByTestId('ws-project')).toHaveCount(2)
  await page.getByTestId('ws-add-project-id-sales').fill('ledger')
  await page.getByTestId('ws-add-project-path-sales').fill('finance/ledger')
  await page.getByTestId('ws-add-project-go-sales').click()
  await expect(page.getByTestId('ws-project-place-sales-ledger')).toContainText('sales/finance/ledger')
  expect(fs.readFileSync(path.join(salesRoot, 'workspace.yaml'), 'utf8')).toContain('ledger: {kind: app, path: finance/ledger}')
  await page.getByTestId('ws-project-remove-sales-ledger').click()
  await page.getByTestId('ws-project-remove-cancel-sales-ledger').click()
  await expect(salesCard.getByTestId('ws-project')).toHaveCount(3)
  await page.getByTestId('ws-project-remove-sales-ledger').click()
  await page.getByTestId('ws-project-remove-confirm-sales-ledger').click()
  await expect(salesCard.getByTestId('ws-project')).toHaveCount(2)
  expect(fs.readFileSync(path.join(salesRoot, 'workspace.yaml'), 'utf8')).not.toContain('ledger')
  expect(fs.existsSync(path.join(salesRoot, 'finance', 'ledger'))).toBe(false)
  // the project at the root of its workspace is the whole workspace: it is not removed
  await expect(page.getByTestId(`ws-project-remove-${workspaceServer.project}-${workspaceServer.project}`)).toBeDisabled()

  // ---- the draft ada-fix of sales opens on one page listing models and portal
  await page.getByTestId('ws-new-name-sales').fill('ada-fix')
  await page.getByTestId('ws-new-create-sales').click()
  const adaFix = salesCard.locator('[data-testid="ws-workspace"][data-workspace$="-ada-fix"]')
  await expect(adaFix).toBeVisible()
  const draftId = (await adaFix.getAttribute('data-workspace'))!
  const workspacesPage = page.url()
  await page.getByTestId(`ws-open-${draftId}`).click()
  await expect(page.getByTestId('wsd-page')).toBeVisible()
  await expect(page.getByTestId('wsd-project')).toHaveCount(2)
  await expect(page.locator('[data-testid="wsd-project"][data-project="models"]')).toBeVisible()
  await expect(page.locator('[data-testid="wsd-project"][data-project="portal"]')).toBeVisible()

  // ---- a file in each project, each written on its project's page
  for (const project of ['models', 'portal']) {
    await page.getByTestId(`wsd-open-${project}`).click()
    await expect(page.getByTestId('wsp-page')).toBeVisible()
    await expect(page.getByTestId('wsp-draft-projects')).toBeVisible()
    await page.getByTestId('wsp-new-path').fill('NOTES.md')
    await page.getByTestId('wsp-new-file').click()
    await expect(page.getByTestId('wsp-editor')).toHaveAttribute('data-path', 'NOTES.md')
    await page.getByTestId('wsp-draft-all').click()
    await expect(page.getByTestId('wsd-page')).toBeVisible()
  }

  // ---- one commit takes both projects' edits
  await expect(page.locator('[data-testid="wsp-change-group"][data-project="models"] [data-testid="wsp-change"]')).toHaveAttribute('data-path', 'models/NOTES.md')
  await expect(page.locator('[data-testid="wsp-change-group"][data-project="portal"] [data-testid="wsp-change"]')).toHaveAttribute('data-path', 'apps/portal/NOTES.md')
  await page.getByTestId('wsp-commit-message').fill('Notes in both')
  await page.getByTestId('wsp-commit').click()
  await expect(page.getByTestId('wsp-committed')).toContainText('Committed')
  const draftFolder = path.join(workspaceServer.directory, 'workspaces', 'sales', draftId)
  const lastCommit = execFileSync('git', ['-C', draftFolder, 'show', '--name-only', '--format=%s', 'HEAD'], { encoding: 'utf8' })
  expect(lastCommit).toContain('Notes in both')
  expect(lastCommit).toContain('models/NOTES.md')
  expect(lastCommit).toContain('apps/portal/NOTES.md')
  await page.goto(workspacesPage)
  await expect(page.getByTestId('ws-projects')).toBeVisible()

  // ---- abandon is asked twice, and keeping it changes nothing
  await page.getByTestId(`ws-abandon-${id}`).click()
  await page.getByTestId(`ws-abandon-cancel-${id}`).click()
  await expect(workspace).toBeVisible()
  await page.getByTestId(`ws-abandon-${id}`).click()
  await page.getByTestId(`ws-abandon-confirm-${id}`).click()
  await expect(workspace).toHaveCount(0)
  await expect(page.getByTestId(`ws-empty-${workspaceServer.project}`)).toBeVisible()
  expect(fs.existsSync(path.join(workspaceServer.directory, 'workspaces', workspaceServer.project, id))).toBe(false)
})
