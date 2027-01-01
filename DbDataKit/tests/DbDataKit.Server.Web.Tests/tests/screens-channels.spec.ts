import { expect, test } from '@playwright/test'
import fs from 'node:fs'
import path from 'node:path'
import { scratchDirectory } from '../playwright.config'
import { signInNewAdmin } from './people'

// The Channels page on the real console: a new install's lifecycle is lifecycles/default.yaml with dev, test and prod; the page edits a channel's kind and may_read,
// and production follows the kind, not the name; the channels list of an earlier release (channels.yaml) is refused, naming it. It invites a console administrator as
// `identity-admin.spec.ts` does, so its name sorts after `first-run` and `identity-home`. It puts the lifecycle back as it found it.
test('the Channels page edits the lifecycle: kind and may_read, production by kind, and an old channels.yaml refused', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Channels Tester', `channels-${Date.now()}@example.com`)
  const file = path.join(scratchDirectory, 'lifecycles', 'default.yaml')
  const started = fs.readFileSync(file, 'utf8')
  expect(started).toContain('schema: lifecycle/1')
  for (const name of ['dev', 'test', 'prod']) expect(started).toContain(`  ${name}:\n`)

  try {
    await page.goto('/channels')
    await expect(page.getByTestId('channels-page')).toBeVisible()
    await expect(page.locator('[data-testid="channels-row"][data-channel="prod"]')).toHaveAttribute('data-kind', 'production')

    // a channel of kind production that is not named prod, which test may read
    await page.getByTestId('channels-add').click()
    const added = page.getByTestId('channels-row').last()
    await added.getByTestId('channels-name').fill('e2e-live')
    await added.getByTestId('channels-kind').selectOption('production')
    const testRow = page.locator('[data-testid="channels-row"][data-channel="test"]')
    await testRow.locator('[data-testid="channels-may-read-channel"][data-other="e2e-live"]').check()
    await page.getByTestId('channels-save').click()
    await expect(page.getByTestId('channels-saved')).toBeVisible()
    const saved = fs.readFileSync(file, 'utf8')
    expect(saved).toContain('  e2e-live:\n    kind: production\n')
    expect(saved).toContain('may_read: [prod, e2e-live]')

    // the rules follow the kind: the console answers e2e-live as production
    const shown = await (await page.request.get('/api/channels')).json()
    expect(shown.channels.find((c: { name: string }) => c.name === 'e2e-live').kind).toBe('production')

    // the channels list of an earlier release is refused, naming it and the lifecycle file
    const old = path.join(scratchDirectory, 'channels.yaml')
    fs.writeFileSync(old, 'schema: channels/1\nchannels:\n  prod: { production: true }\n')
    try {
      await page.reload()
      await expect(page.getByTestId('channels-file-problem')).toContainText('channels.yaml')
      await expect(page.getByTestId('channels-file-problem')).toContainText('lifecycles/default.yaml')
    } finally {
      fs.rmSync(old, { force: true })
    }
    await page.reload()
    await expect(page.getByTestId('channels-file-problem')).toHaveCount(0)
  } finally {
    // the lifecycle as the install started, so the stories after this one find prod, test and dev
    const put = await page.request.put('/api/channels', {
      data: {
        channels: [{ name: 'prod', kind: 'production', may_read: [] }, { name: 'test', kind: 'test', may_read: ['prod'] }, { name: 'dev', kind: 'development', may_read: ['prod'] }],
        confirm_leaving: true,
      },
    })
    expect(put.status()).toBe(200)
  }
})
