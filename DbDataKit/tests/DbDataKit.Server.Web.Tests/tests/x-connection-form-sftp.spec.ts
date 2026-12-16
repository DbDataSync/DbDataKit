import { expect, test } from '@playwright/test'
import { generateKeyPairSync } from 'node:crypto'
import fs from 'node:fs'
import { signInNewAdmin } from './people'

// The form of an SFTP connection on the console's real connections API, against the SFTP server of testenv (`testenv/testenv.sh up sftp`; docs/testing-environment.md): the
// administrator fills the host, port, user and folder in the form (which writes the same file the text editor shows), saves, pastes the private key into the screen (it goes to the
// console's secret store, never into the file), and Test signs in and lists the folder. A key the server does not know is then refused, and Test says the sign-in was rejected.
// Skipped, saying what to start, without the server's variables; CI starts it and sets DBDATAKIT_TEST_REQUIRE_FILE_SERVERS, which makes a missing variable a failure.
// It signs in a new administrator, so it sorts after `identity-home` and `first-run`.
const required = process.env.DBDATAKIT_TEST_REQUIRE_FILE_SERVERS === 'true'
const sftp = {
  host: process.env.DBDATAKIT_TEST_SFTP_HOST,
  port: process.env.DBDATAKIT_TEST_SFTP_PORT,
  user: process.env.DBDATAKIT_TEST_SFTP_USER,
  root: process.env.DBDATAKIT_TEST_SFTP_ROOT,
  keyFile: process.env.DBDATAKIT_TEST_SFTP_KEY_FILE,
}
const missing = Object.entries(sftp).filter(([, v]) => !v).map(([k]) => k)

test('the SFTP form signs in with a pasted key and lists the folder, and a key the server does not know is a rejected sign-in', async ({ page, context, baseURL }) => {
  if (missing.length > 0) {
    if (required) throw new Error(`The SFTP server's variables are required but not set (${missing.join(', ')}): testenv/testenv.sh up sftp, then testenv/testenv.sh env dbdatakit.`)
    test.skip(true, 'Start the SFTP server: testenv/testenv.sh up sftp, then eval "$(testenv/testenv.sh env dbdatakit)".')
  }
  await signInNewAdmin(page, context, baseURL!, 'Form Tester', `connection-form-${Date.now()}@example.com`)
  await page.goto('/connections')
  await expect(page.getByTestId('outside-connections')).toBeVisible()

  await page.getByTestId('outside-new-name').fill('drop')
  await page.getByTestId('outside-new-kind').selectOption('sftp')
  await page.getByTestId('outside-new-start').click()
  await expect(page.getByTestId('outside-form')).toBeVisible()

  // the form writes into the file: what is typed shows in the text, and the private key is named by its reference in the store
  await page.getByTestId('outside-form-file_server.host').fill(sftp.host!)
  await page.getByTestId('outside-form-file_server.port').fill(sftp.port!)
  await page.getByTestId('outside-form-file_server.root').fill(sftp.root!)
  await page.getByTestId('outside-form-sign_in.user').fill(sftp.user!)
  await expect(page.getByTestId('outside-form-sign_in.method')).toHaveValue('ssh_key')
  await expect(page.getByTestId('outside-form-tls.verify')).not.toBeChecked()          // the template takes any host key until one is pinned
  const editor = page.getByTestId('outside-yaml').locator('.monaco-editor')
  await expect(editor).toContainText(`port: ${sftp.port}`)
  await expect(editor).toContainText(`user: ${sftp.user}`)
  await expect(editor).toContainText('private_key_secret: secret:dbdatakit:server:connection:drop:private_key')

  await page.getByTestId('outside-save').click()
  const row = page.locator('[data-testid="outside-row"][data-name="drop"]')
  await expect(row).toHaveAttribute('data-kind', 'sftp')
  await expect(page.locator('[data-testid="outside-diagnostic"][data-severity="error"]')).toHaveCount(0)
  const key = page.locator('[data-testid="outside-secret"][data-field="private_key"]')
  await expect(key).toHaveAttribute('data-available', 'false')

  // the key the server knows, pasted whole (several lines) into the screen
  const known = fs.readFileSync(sftp.keyFile!, 'utf8')
  await key.getByTestId('outside-secret-input').fill(known)
  await key.getByTestId('outside-secret-save').click()
  await expect(key).toHaveAttribute('data-available', 'true')
  expect(await page.content()).not.toContain(known.split('\n')[1])

  await page.getByTestId('outside-test').click()
  const result = page.getByTestId('outside-test-result')
  await expect(result).toHaveAttribute('data-ok', 'true', { timeout: 30_000 })
  await expect(result).toContainText(`listed the folder ${sftp.root}`)
  await expect(result).toContainText('The server shows SHA256:')          // not pinned yet: Test names the fingerprint to confirm and pin

  // a key the server does not know: the sign-in is rejected, said in words
  const unknown = generateKeyPairSync('rsa', { modulusLength: 2048, privateKeyEncoding: { type: 'pkcs1', format: 'pem' }, publicKeyEncoding: { type: 'pkcs1', format: 'pem' } }).privateKey
  await key.getByTestId('outside-secret-input').fill(unknown)
  await key.getByTestId('outside-secret-save').click()
  await expect(key.getByTestId('outside-secret-input')).toHaveValue('')
  await page.getByTestId('outside-test').click()
  await expect(result).toHaveAttribute('data-ok', 'false', { timeout: 30_000 })
  await expect(result).toHaveAttribute('data-signin', 'rejected')
  await expect(result).toContainText('did not accept the sign-in')
})
