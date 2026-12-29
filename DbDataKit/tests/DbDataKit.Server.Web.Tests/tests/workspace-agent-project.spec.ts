import { expect, test } from '@playwright/test'
import { workspaceEditServer } from '../playwright.config'
import { signInNewAdmin } from './people'

// An agent project on the editing Workspace server, through the console: a person makes it, runs its scripted conversation (no model is called; the replies are written in the file), and opens a knowledge file,
// whose preview lists the agent the instruction reaches and follows what is typed. It invites an administrator, so it sorts after identity-home, which needs a console with no user.
const project = 'helper'

test('a person runs the scripted conversation of an agent project and reads which agents an instruction reaches', async ({ page, context, baseURL }) => {
  test.setTimeout(180_000)
  await signInNewAdmin(page, context, baseURL!, 'Agent Author', `agent-project-${Date.now()}@example.com`)

  await page.goto('/instances')
  const row = page.getByTestId(`instance-row-${workspaceEditServer.name}`)
  await expect(row.getByTestId('instance-status')).toHaveText('Ready', { timeout: 30_000 })
  await row.getByTestId('instance-open-link').click()

  // ---- a new agent project from the kind's template, and a draft of it
  await page.getByTestId('ws-new-project-open').click()
  await page.getByTestId('ws-new-project-id').fill(project)
  await page.getByTestId('ws-new-project-kind').selectOption('agent')
  await page.getByTestId('ws-new-project-create').click()
  await page.getByTestId(`ws-new-name-${project}`).fill('talk')
  await page.getByTestId(`ws-new-create-${project}`).click()
  const listed = page.locator('[data-testid="ws-workspace"][data-workspace$="-talk"]')
  await page.getByTestId(`ws-open-${(await listed.getAttribute('data-workspace'))!}`).click()
  await expect(page.getByTestId('wsp-page')).toBeVisible()

  // ---- the scripted conversation passes, and shows what the agent was given
  await page.getByTestId('wsp-tab-conversations').click()
  await page.getByTestId('wsp-conversations-run').click()
  await expect(page.getByTestId('wsp-conversations-result')).toHaveAttribute('data-ok', 'true', { timeout: 30_000 })
  await expect(page.getByTestId('wsp-turn-answer')).toContainText('Ana can sign in.')
  await expect(page.getByTestId('wsp-turn-call')).toContainText('user_list')
  await expect(page.getByTestId('wsp-turn-given')).toContainText('naming.md')

  // ---- the instruction's preview lists the agent it reaches, and follows the text as typed
  await page.locator('[data-testid="wsp-file"][data-path="knowledge/naming.md"]').click()
  const agent = page.getByTestId('wsp-knowledge-agent')
  await expect(agent).toHaveAttribute('data-agent', project)
  await expect(agent).toHaveAttribute('data-reach', 'given')
  await page.getByTestId('wsp-code').locator('.monaco-editor').click()
  await page.keyboard.press('Control+A')
  await page.keyboard.insertText('---\nknowledge: 1\ntitle: Front ends only\nrole: instruction\nowner: administrators\nfor: {audience: front-end}\n---\nText.\n')
  await expect(agent).toHaveAttribute('data-reach', 'none')
})
