import { expect, test } from '@playwright/test'
import fs from 'node:fs'
import path from 'node:path'
import { scratchDirectory } from '../playwright.config'
import { signInNewAdmin } from './people'

// The console's configuration history on the real console: a connection saved through the API is a commit in the person's name, a hand edit of its file on the machine is listed until an administrator
// commits it, and undoing that commit writes the file back. It invites a console administrator as `identity-admin.spec.ts` does, so its name sorts after `first-run` and `identity-home`.
const connection = (endpoint: string) => `schema: connection/2\nkind: http\nname: e2e-history\nendpoint: ${endpoint}\n`

test('a saved connection is a commit by its person, a hand edit waits to be committed, and undoing a commit writes the file back', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'History Tester', `history-${Date.now()}@example.com`)
  const api = page.request
  const file = path.join(scratchDirectory, 'connections', 'e2e-history.yml')

  expect((await api.put('/api/outside-connections/e2e-history', { data: { yaml: connection('https://api.example.com/v1') } })).status()).toBe(200)
  expect((await api.put('/api/outside-connections/e2e-history', { data: { yaml: connection('https://api.example.com/v2') } })).status()).toBe(200)

  // the newest commit is the change, by the person, and shows what it changed
  await page.goto('/config-history')
  await expect(page.getByTestId('config-history')).toBeVisible()
  const change = page.getByTestId('config-commit').first()
  await expect(change).toContainText("Change the connection 'e2e-history'")
  await expect(change.getByTestId('config-commit-author')).toHaveText('History Tester')
  await change.getByTestId('config-commit-toggle').click()
  await expect(change.getByTestId('config-diff-before')).toContainText('/v1')
  await expect(change.getByTestId('config-diff-after')).toContainText('/v2')

  // an edit on the machine is listed, and nothing can be undone until it is committed
  fs.appendFileSync(file, '# added on the machine\n')
  await page.reload()
  await expect(page.getByTestId('config-uncommitted-file').filter({ hasText: 'connections/e2e-history.yml' })).toHaveAttribute('data-kind', 'modified')
  await page.getByTestId('config-commit').first().getByTestId('config-commit-toggle').click()
  await expect(page.getByTestId('config-commit-undo')).toBeDisabled()
  await page.getByTestId('config-uncommitted-note').fill('A comment added on the machine')
  await page.getByTestId('config-uncommitted-commit').click()
  await expect(page.getByTestId('config-uncommitted')).toHaveCount(0)
  const handEdit = page.getByTestId('config-commit').first()
  await expect(handEdit).toContainText('A comment added on the machine')
  await expect(handEdit.getByTestId('config-commit-author')).toHaveText('History Tester')

  // undoing the committed hand edit writes the file back as it was, in a new commit
  await handEdit.getByTestId('config-commit-toggle').click()
  const undone = page.waitForResponse((r) => r.url().includes('/revert') && r.request().method() === 'POST')
  await handEdit.getByTestId('config-commit-undo').click()
  expect((await undone).status()).toBe(200)
  // the open card has its own "Undo this change" button, so the new commit is known by its message
  await expect(page.getByTestId('config-commit').first().getByTestId('config-commit-toggle')).toHaveText(/^Undo [0-9a-f]{7}$/)
  expect(fs.readFileSync(file, 'utf8')).not.toContain('added on the machine')

  // the connection goes, which is a commit too
  expect((await api.delete('/api/outside-connections/e2e-history')).status()).toBe(204)
})
