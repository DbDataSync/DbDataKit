import { expect, type Page, type Route } from '@playwright/test'
import { createHash } from 'node:crypto'
import fs from 'node:fs'
import os from 'node:os'
import path from 'node:path'
import { PRODUCT } from '../../../../Shared/web/shell/src/products'

// The Runner screens' editors (plan 33, UE08, UE10, UE11) against a runner whose management routes are mocked in the page, the way `gateway-apps-editors-screen.ts` does for the Gateway: the console's relay is its own route, so the story needs the
// signed-in console only and takes no port (the runner's side is DbDataRunner.Tests: ScreenRoutesTests and PublishApiTests, and the console's own side is ConsoleRunnerTests and EmbeddedRunnerTests). The mock keeps state, answers the routes the
// screens call with the words of the runner's own refusals, and keeps every body it is sent, so a story checks what the screen SENDS as well as what it shows.

export const RUNNER = 'runner-1'
const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })

export interface MockBinding { channel: string; slot: string; bound_to: string; revision: number }

export interface MockRunner {
  /** Every body the screen sent, by `METHOD route`. */
  sent: Record<string, unknown[]>
  bindings: MockBinding[]
  requireSignatures: boolean
  /** The next bind call finds the slot changed by someone else (answered 409 as the runner does). */
  conflictNext: boolean
  /** Makes every write answer 403 as a runner does for a person without the role. */
  deny: boolean
  /** The hashes of the files the runner holds, and the order of the calls that asked for or sent them. */
  artifacts: Set<string>
  fileCalls: string[]
  /** The instances of the group: their labels (`source` is who set each) and whether they are live. */
  instances: { id: string; host: string; live: boolean; labels: { label: string; source: 'admin' | 'reported' }[] }[]
  /** The `outbound:` setting of the runner's server.yaml: null when the file has no line. */
  outbound: string[] | null
  /** The runner's Kerberos accounts by name, as `GET /api/v1/kerberos/accounts` answers them, and the password the mock domain takes for each account. */
  kerberos: Map<string, Record<string, unknown>>
  domainPasswords: Record<string, string>
  /** What was published from files, by package name: the versions in the order they were made. */
  published: Map<string, { version: number; channel: string; mode: string; manifest: string; content: string }[]>
  lastBody: (key: string) => unknown | undefined
}

const SLOTS = [
  { channel: 'prod', slot: 'source', kind: 'sqlserver', tasks: ['check', 'load'], versions: [1, 2] },
  { channel: 'prod', slot: 'target', kind: 'postgres', tasks: ['load'], versions: [2] },
  { channel: 'test', slot: 'source', kind: 'sqlserver', tasks: ['load'], versions: [1] },
]

/** A runner with the package `orders`: version 1 serves on `prod` and `test`, version 2 is staged on `prod` and wants a second slot (`target`) that nothing binds yet. */
export async function mockRunner(page: Page): Promise<MockRunner> {
  const mock: MockRunner = {
    sent: {}, requireSignatures: false, conflictNext: false, deny: false, artifacts: new Set(), fileCalls: [], published: new Map(), outbound: null,
    kerberos: new Map(), domainPasswords: { 'svc-etl': 'Domain-pass-1' },
    instances: [
      { id: 'a1111111-1111-4111-8111-111111111111', host: 'orders-1', live: true, labels: [{ label: 'os:linux', source: 'reported' }, { label: 'ssd', source: 'admin' }] },
      { id: 'b2222222-2222-4222-8222-222222222222', host: 'orders-2', live: false, labels: [{ label: 'os:linux', source: 'reported' }] },
    ],
    bindings: [{ channel: 'prod', slot: 'source', bound_to: 'erp', revision: 1 }, { channel: 'test', slot: 'source', bound_to: 'erp-test', revision: 1 }],
    lastBody: (key) => mock.sent[key]?.at(-1),
  }
  const heads = [{ channel: 'prod', active: 1, previous: null, staged: 2 }, { channel: 'test', active: 1, previous: null, staged: null }]
  const detail = () => ({
    kind: 'integration', name: 'orders', owner: null, latest_version: 2,
    versions: [2, 1].map((v) => ({ version: v, hash: 'h' + v, published_by: 'ada', published_at: '2026-11-08T10:00:00Z', note: null, depends_on: [], files: 3 })),
    channels: heads,
    staging: [{ channel: 'prod', version: 2, summary: '0 of 1 runners ready', all_ready: false, failed: [], losses: [], needs_confirmation: false }],
    bindings: mock.bindings, slots: SLOTS, instances: [], events: [],
  })

  await page.route('**/api/instances', (route) => route.request().method() === 'GET'
    ? json(route, [{ id: RUNNER, name: 'Orders runner', url: 'https://runner.invalid', product: PRODUCT.runner, version: '1', apiVersion: 1, reachable: true, ready: true, problem: null, pairedAt: null }])
    : route.fallback())
  await page.route(`**/relay/${RUNNER}/api/v1/**`, async (route) => {
    const request = route.request()
    const method = request.method()
    const tail = new URL(request.url()).pathname.slice(`/relay/${RUNNER}/api/v1/`.length)
    const parts = tail.split('/').map(decodeURIComponent)
    const body = method === 'GET' || method === 'HEAD' || parts[0] === 'artifacts' ? undefined : request.postDataJSON() as Record<string, any>
    if (method !== 'GET' && method !== 'HEAD' && parts[0] !== 'artifacts') (mock.sent[`${method} ${tail}`] ??= []).push(body ?? null)
    const refuse = (status: number, message: string) => json(route, { error: message }, status)
    const needsAdmin = () => refuse(403, 'This needs the admin role.')

    const instanceRow = (i: MockRunner['instances'][number]) => ({ id: i.id, host: i.host, version: '1.0.0', started: '2026-11-08T08:00:00Z', heartbeat: '2026-11-08T10:00:00Z', this: i.live, live: i.live, state: i.live ? 'Running' : 'Gone', labels: i.labels, capabilities: { os: 'linux' }, running: 0 })
    // the task that requires the label `gpu` waits while no live runner has it, as the scheduler's own reason says
    const gpu = mock.instances.some((i) => i.live && i.labels.some((l) => l.label === 'gpu'))
    const task = { package: 'orders', channel: 'prod', task: 'load', version: 1, next_due: null, last_run: null, running: 0, queued: gpu ? 0 : 1, next_attempt_at: null, paused: false, paused_by: null, problem: null, required_labels: ['gpu'], owner: 'runner',
      waiting_reason: gpu ? null : "No live runner has the label 'gpu' that the task requires." }
    if (method === 'GET' && tail === 'status') {
      return json(route, { product: PRODUCT.runner, version: '1', group: 'main', running: true, state_engine: 'postgres', channels: ['prod', 'test'], capabilities: {}, tasks: [task], instances: mock.instances.filter((i) => i.live).map(instanceRow), problems: [] })
    }
    if (method === 'GET' && tail === 'instances') return json(route, { group: 'main', this: mock.instances[0]!.id, instances: mock.instances.map(instanceRow) })
    if (method === 'PUT' && parts[0] === 'instances' && parts[2] === 'labels') {
      if (mock.deny) return needsAdmin()
      const instance = mock.instances.find((i) => i.id === parts[1] && i.live)
      if (!instance) return refuse(404, `There is no running instance '${parts[1]}' in this group.`)
      const wanted = (body!.labels as string[]).map((l) => l.trim().replace(/\s*:\s*/, ':'))
      for (const label of wanted) {
        if (!/^[A-Za-z0-9][A-Za-z0-9_.:=-]{0,63}$/.test(label)) return refuse(400, `'${label}' is not a label: letters, digits and . _ : = - with no spaces, at most 64, such as gpu or network:outside.`)
        if (instance.labels.some((l) => l.source === 'reported' && l.label === label)) return refuse(400, `'${label}' is reported by the runner itself (its capabilities) and cannot be set by hand; leave it out.`)
      }
      const have = instance.labels.filter((l) => l.source === 'admin').map((l) => l.label)
      const added = wanted.filter((l) => !have.includes(l)).sort()
      const removed = have.filter((l) => !wanted.includes(l)).sort()
      instance.labels = [...instance.labels.filter((l) => l.source === 'reported'), ...[...new Set(wanted)].sort().map((label) => ({ label, source: 'admin' as const }))]
      return json(route, { instance: instance.id, host: instance.host, labels: instance.labels, added, removed })
    }
    if (method === 'GET' && tail === 'connections') {
      return json(route, { connections: ['erp', 'erp-test', 'warehouse'].map((name) => ({ name, kind: 'sqlserver', secret_ref: null, roles: ['run'], used_by: [] })) })
    }
    // the runner's one database connection, erp on sql01.internal:1433: a list without that address cuts it off
    const cutOff = (entries: string[] | null) => entries === null || entries.some((e) => e.trim() === 'tcp://sql01.internal:1433') ? []
      : [{ connection: 'erp', destination: 'sql01.internal:1433', problem: 'sql01.internal:1433 is not on the outbound list, so the connection is refused.' }]
    const outbound = () => ({ restricted: mock.outbound !== null, entries: mock.outbound, additions: [{ reason: 'the console this server joined', destination: 'console.internal:8790' }], connections: cutOff(mock.outbound) })
    if (method === 'GET' && tail === 'outbound') return json(route, outbound())
    const wrongEntry = (entries: string[] | null) => (entries ?? []).find((e) => !/^(https?|ssh|git|tcp):\/\/[^/?#@\s]+$/.test(e.trim()))
    if (method === 'POST' && tail === 'outbound/check') {
      if (mock.deny) return needsAdmin()
      return json(route, { cut_off: cutOff(body!.entries as string[] | null) })
    }
    if (method === 'PUT' && tail === 'outbound') {
      if (mock.deny) return needsAdmin()
      const entries = body!.entries as string[] | null
      const wrong = wrongEntry(entries)
      if (wrong) return refuse(400, `the group's outbound list: outbound entry \`${wrong}\` holds more than a host and a port (no path, query, login or space).`)
      const cut = cutOff(entries)
      if (cut.length > 0 && body!.confirm !== true) return json(route, { error: 'This list would cut off 1 connection of the service: erp. Confirm to save it anyway.', cut_off: cut }, 409)
      mock.outbound = entries === null ? null : entries.map((e) => e.trim())
      return json(route, outbound())
    }
    // the Kerberos accounts: the mock domain CORP.EXAMPLE.COM takes the password in `domainPasswords` and refuses another in the words of the runner's KDC client
    if (parts[0] === 'kerberos' && parts[1] === 'accounts') {
      if (mock.deny) return needsAdmin()
      const name = parts[2]
      if (method === 'GET' && name === undefined) return json(route, { accounts: [...mock.kerberos.values()] })
      if (method === 'PUT' && name !== undefined) {
        const realm = String(body!.domain).toUpperCase()
        const account = String(body!.account)
        if (mock.domainPasswords[account] === undefined) return refuse(422, `The domain ${realm} has no account ${account}. Name the account by its sAMAccountName, without the domain.`)
        if (mock.domainPasswords[account] !== body!.password) return refuse(422, `The password of ${account}@${realm} is not right.`)
        const made = {
          format: 'kerberos-account/1', name: name.toLowerCase(), account, principal: `${account}@${realm}`, realm, domain: String(body!.domain), kdcs: body!.kdcs, key_version: 3,
          encryption_types: ['aes256-cts-hmac-sha1-96', 'aes128-cts-hmac-sha1-96'], spns: body!.spns, created: '2026-12-16T09:00:00.0000000+00:00', created_by: 'ada', password_expires: '2027-03-01T00:00:00.0000000+00:00',
        }
        mock.kerberos.set(made.name, made)
        return json(route, made)
      }
      if (name !== undefined && !mock.kerberos.has(name)) return refuse(404, `This service holds no Kerberos account '${name}'.`)
      if (method === 'POST' && parts[3] === 'check') {
        const a = mock.kerberos.get(name!)!
        return json(route, { ok: true, message: `The domain signs ${a.principal} in with the keytab's aes256-cts-hmac-sha1-96 key, version 3.`, key_version: 3, domain_key_version: 3, password_expires: a.password_expires, kdc: 'dc1.corp.example.com' })
      }
      if (method === 'DELETE') { mock.kerberos.delete(name!); return json(route, { name, removed: true }) }
    }
    if (method === 'GET' && tail === 'settings') return json(route, { require_signatures: mock.requireSignatures, max_artifact_bytes: 536870912 })
    if (method === 'PUT' && tail === 'settings/require_signatures') {
      if (mock.deny) return needsAdmin()
      mock.requireSignatures = body!.value
      return json(route, { require_signatures: mock.requireSignatures })
    }
    if (method === 'GET' && tail === 'definitions/integration') {
      const made = [...mock.published].map(([name, versions]) => {
        const last = versions.at(-1)!
        return { name, latest_version: last.version, owner: null, channels: [{ channel: last.channel, active: last.mode === 'serve' ? last.version : null, previous: null, staged: last.mode === 'stage' ? last.version : null }] }
      })
      return json(route, { kind: 'integration', definitions: [{ name: 'orders', latest_version: 2, owner: null, channels: heads }, ...made] })
    }
    if (method === 'GET' && tail === 'definitions/integration/orders') return json(route, detail())
    if (method === 'HEAD' && parts[0] === 'artifacts') {
      mock.fileCalls.push(`HEAD ${parts[1]!.slice(0, 8)}`)
      return route.fulfill({ status: mock.artifacts.has(parts[1]!) ? 200 : 404 })
    }
    if (method === 'PUT' && parts[0] === 'artifacts') {
      if (mock.deny) return needsAdmin()
      const named = parts[1]!
      const actual = createHash('sha256').update(request.postDataBuffer() ?? Buffer.alloc(0)).digest('hex')
      if (actual !== named) return refuse(400, `The bytes sent for ${named} hash to ${actual}.`)
      const already = mock.artifacts.has(named)
      mock.artifacts.add(named)
      mock.fileCalls.push(`PUT ${named.slice(0, 8)}`)
      return json(route, { sha256: named, size: request.postDataBuffer()?.length ?? 0, already_stored: already })
    }
    if (method === 'PUT' && parts[0] === 'definitions' && parts[1] === 'integration') {
      if (mock.deny) return needsAdmin()
      const name = parts[2]!
      if (mock.requireSignatures) return refuse(403, `This runner requires signed versions (require_signatures is on) and the integration '${name}' has no valid signature (the version is unsigned). Publish it signed, or have an administrator turn require_signatures off.`)
      const missing = (body!.artifacts as { sha256: string }[]).find((a) => !mock.artifacts.has(a.sha256))
      if (missing) return refuse(400, `The file ${missing.sha256} has not been uploaded.`)
      const versions = mock.published.get(name) ?? []
      const content = JSON.stringify([body!.manifest, body!.artifacts])
      const same = versions.at(-1)?.content === content
      const version = same ? versions.at(-1)!.version : versions.length + 1
      if (!same) { versions.push({ version, channel: body!.channel, mode: body!.mode, manifest: body!.manifest, content }); mock.published.set(name, versions) }
      const tasks = [...(body!.manifest as string).matchAll(/^ {2}- name: (\S+)/gm)].map((m) => m[1])
      return json(route, { kind: 'integration', name, channel: body!.channel, version, changed: !same, mode: body!.mode, signature: 'unsigned', tasks })
    }
    if (method === 'PUT' && parts[0] === 'bindings' && parts[2] === 'integration') {
      const channel = parts[1]!
      if (mock.deny) return needsAdmin()
      const slots = body!.slots as Record<string, string>
      if (mock.conflictNext) {
        mock.conflictNext = false
        const [slot] = Object.keys(slots)
        const row = mock.bindings.find((b) => b.channel === channel && b.slot === slot)!
        row.revision += 1
        return refuse(409, `The slot '${slot}' of integration '${parts[3]}' in channel '${channel}' is at revision ${row.revision}, not ${body!.expected_revision}: it was bound since you looked.`)
      }
      for (const [slot, to] of Object.entries(slots)) {
        if (!to.trim()) return refuse(400, `The slot '${slot}' must be bound to something.`)
        const row = mock.bindings.find((b) => b.channel === channel && b.slot === slot)
        if (row) { row.bound_to = to; row.revision += 1 } else mock.bindings.push({ channel, slot, bound_to: to, revision: 1 })
      }
      return json(route, { name: parts[3], channel, bindings: mock.bindings.filter((b) => b.channel === channel) })
    }
    return json(route, { error: 'There is no such call.' }, 404)
  })
  return mock
}

export const bindingRow = (page: Page, channel: string, slot: string) =>
  page.locator(`[data-testid="runner-bindings"][data-channel="${channel}"] [data-testid="runner-binding-row"][data-slot="${slot}"]`)

/** UE08: bind the slots of a package per channel, and the require-signatures switch, with the runner's refusals shown in its words. */
export async function bindingsStory(page: Page) {
  const outside: string[] = []
  const origin = new URL(page.url()).origin
  page.on('request', (request) => { if (/^https?:/.test(request.url()) && !request.url().startsWith(origin)) outside.push(request.url()) })
  const runner = await mockRunner(page)

  // ---- the publishing setting: off; turning it on says what it does while signatures are not built, and sends the value
  await page.goto(`/servers/${RUNNER}/packages`)
  await expect(page.getByTestId('runner-require-signatures')).toHaveAttribute('data-value', 'false')
  await page.getByTestId('runner-require-signatures-toggle').click()
  await expect(page.getByTestId('runner-confirm-dialog')).toContainText('every new publish is refused')
  await page.getByTestId('runner-confirm-cancel').click()
  expect(runner.sent['PUT settings/require_signatures']).toBeUndefined()
  await page.getByTestId('runner-require-signatures-toggle').click()
  await page.getByTestId('runner-confirm-go').click()
  await expect(page.getByTestId('runner-require-signatures')).toHaveAttribute('data-value', 'true')
  expect(runner.lastBody('PUT settings/require_signatures')).toEqual({ value: true })
  await page.getByTestId('runner-require-signatures-toggle').click()
  await page.getByTestId('runner-confirm-go').click()
  await expect(page.getByTestId('runner-require-signatures')).toHaveAttribute('data-value', 'false')

  // a refusal by role is shown in the runner's words and the switch stays as it was
  runner.deny = true
  await page.getByTestId('runner-require-signatures-toggle').click()
  await page.getByTestId('runner-confirm-go').click()
  await expect(page.getByTestId('runner-confirm-dialog')).toContainText('This needs the admin role.')
  await expect(page.getByTestId('runner-require-signatures')).toHaveAttribute('data-value', 'false')
  await page.getByTestId('runner-confirm-cancel').click()
  runner.deny = false

  // ---- the package: each channel lists the slots of the served and the staged version with what they are bound to
  await page.getByTestId('runner-package-link').click()
  const prod = page.locator('[data-testid="runner-bindings"][data-channel="prod"]')
  const test = page.locator('[data-testid="runner-bindings"][data-channel="test"]')
  await expect(prod.getByTestId('runner-binding-row')).toHaveCount(2)
  await expect(test.getByTestId('runner-binding-row')).toHaveCount(1)
  await expect(bindingRow(page, 'prod', 'source')).toHaveAttribute('data-bound', 'erp')
  await expect(bindingRow(page, 'prod', 'source')).toContainText('sqlserver')
  await expect(bindingRow(page, 'prod', 'source')).toContainText('check, load')
  await expect(bindingRow(page, 'prod', 'target')).toHaveAttribute('data-bound', '')
  await expect(prod.getByTestId('runner-bindings-unbound')).toContainText('Not bound yet: target')
  await expect(test.getByTestId('runner-bindings-unbound')).toHaveCount(0)   // a channel binds its own

  // ---- Save waits for a change and for a value it can send, and says why
  const save = prod.getByTestId('runner-bindings-save')
  await expect(save).toBeDisabled()
  await expect(prod.getByTestId('runner-bindings-why')).toContainText('Change a connection first.')
  await bindingRow(page, 'prod', 'target').getByTestId('runner-binding-input').fill('a b')
  await expect(prod.getByTestId('runner-bindings-why')).toContainText('without spaces')
  await expect(save).toBeDisabled()
  await bindingRow(page, 'prod', 'target').getByTestId('runner-binding-input').fill('warehouse')
  await expect(save).toBeEnabled()
  await save.click()
  await expect(prod.getByTestId('runner-bindings-saved')).toContainText('Bound in prod: target.')
  await expect(bindingRow(page, 'prod', 'target')).toHaveAttribute('data-bound', 'warehouse')
  await expect(prod.getByTestId('runner-bindings-unbound')).toHaveCount(0)
  expect(runner.lastBody('PUT bindings/prod/integration/orders')).toEqual({ slots: { target: 'warehouse' } })   // a slot with no binding carries no revision

  // ---- one bound slot changed carries its revision; a change made meanwhile is refused in the runner's words and what was typed stays
  runner.conflictNext = true
  await bindingRow(page, 'prod', 'source').getByTestId('runner-binding-input').fill('erp2')
  await save.click()
  await expect(prod).toContainText("The slot 'source' of integration 'orders' in channel 'prod' is at revision 2, not 1: it was bound since you looked.")
  expect(runner.lastBody('PUT bindings/prod/integration/orders')).toEqual({ slots: { source: 'erp2' }, expected_revision: 1 })
  await expect(bindingRow(page, 'prod', 'source').getByTestId('runner-binding-input')).toHaveValue('erp2')
  await expect(bindingRow(page, 'prod', 'source')).toHaveAttribute('data-revision', '2')   // the screen read the channel again after the refusal
  await bindingRow(page, 'prod', 'source').getByTestId('runner-binding-input').fill('erp3')
  await save.click()
  await expect(bindingRow(page, 'prod', 'source')).toHaveAttribute('data-bound', 'erp3')
  expect(runner.lastBody('PUT bindings/prod/integration/orders')).toEqual({ slots: { source: 'erp3' }, expected_revision: 2 })   // the revision read again after the refusal

  // ---- the known connections are offered, and the test channel is untouched
  await expect(page.locator('#runner-known-connections-prod option')).toHaveCount(3)
  await expect(bindingRow(page, 'test', 'source')).toHaveAttribute('data-bound', 'erp-test')

  // ---- a refusal by role is shown in the runner's words
  runner.deny = true
  await bindingRow(page, 'test', 'source').getByTestId('runner-binding-input').fill('other')
  await test.getByTestId('runner-bindings-save').click()
  await expect(test).toContainText('This needs the admin role.')
  expect(outside).toEqual([])   // nothing went to another origin
}

const sha = (bytes: string | Buffer) => createHash('sha256').update(bytes).digest('hex')

/** A package folder in the temporary directory: a manifest (`package.yaml`), a launch file, notes and a file in a sub folder. */
export function makePackageFolder(name: string, notes = 'notes v1'): { directory: string; manifest: string; files: Record<string, string> } {
  const directory = fs.mkdtempSync(path.join(os.tmpdir(), `ddk-pkg-${name}-`))
  const manifest = `schema: package/1\nname: ${name}\nlaunch: { assembly: app.dll }\ntasks:\n  - name: load\n  - name: check\n`
  const files: Record<string, string> = { 'app.dll': 'dll bytes', 'notes.txt': notes, 'sub/data.json': '{"a":1}' }
  fs.writeFileSync(path.join(directory, 'package.yaml'), manifest)
  for (const [file, text] of Object.entries(files)) {
    fs.mkdirSync(path.dirname(path.join(directory, file)), { recursive: true })
    fs.writeFileSync(path.join(directory, file), text)
  }
  return { directory, manifest, files }
}

/** UE10: publish a package from a folder chosen in the browser: read and hashed there, only the files the runner lacks sent, staged or served, the runner's refusal in its words. */
export async function publishFilesStory(page: Page) {
  const outside: string[] = []
  const origin = new URL(page.url()).origin
  page.on('request', (request) => { if (/^https?:/.test(request.url()) && !request.url().startsWith(origin)) outside.push(request.url()) })
  const runner = await mockRunner(page)
  const pkg = makePackageFolder('invoices')
  const card = page.getByTestId('runner-pub')

  await page.goto(`/servers/${RUNNER}/packages`)
  await expect(page.getByTestId('runner-package-row')).toHaveCount(1)
  await expect(card.getByTestId('runner-pub-button')).toBeDisabled()
  await expect(card.getByTestId('runner-pub-why')).toContainText('Choose the folder of the package.')

  // ---- a folder: its files are listed (the manifest is not one of them), the package is named by the manifest, the channel is asked for
  await card.getByTestId('runner-pub-folder').setInputFiles(pkg.directory)
  await expect(card.getByTestId('runner-pub-files')).toHaveAttribute('data-count', '3')
  await expect(card.getByTestId('runner-pub-file')).toHaveText(['app.dll', 'notes.txt', 'sub/data.json'])
  await expect(card.getByTestId('runner-pub-manifest-read')).toHaveAttribute('data-package', 'invoices')
  await expect(card.getByTestId('runner-pub-manifest-read')).toContainText('package.yaml in the folder')
  await expect(card.getByTestId('runner-pub-button')).toBeDisabled()
  await expect(card.getByTestId('runner-pub-why')).toContainText('Name the channel.')
  await card.getByTestId('runner-pub-channel').fill('Dev')
  await expect(card.getByTestId('runner-pub-why')).toContainText('not a channel name')
  await card.getByTestId('runner-pub-channel').fill('dev')
  await expect(card.getByTestId('runner-pub-button')).toBeEnabled()

  // ---- staged: every file is asked about and sent, then the version is published naming each by its hash
  await card.getByTestId('runner-pub-button').click()
  await expect(card.getByTestId('runner-pub-folder-summary')).toContainText('3 file(s)')
  await expect(card.getByTestId('runner-pub-done')).toBeVisible({ timeout: 30_000 })
  await expect(card.getByTestId('runner-pub-summary')).toContainText('Version 1 of invoices is staged on dev')
  await expect(card.getByTestId('runner-pub-counts')).toContainText('3 file(s) sent, 0 already on the runner.')
  await expect(card.getByTestId('runner-pub-task')).toHaveCount(2)
  expect(runner.fileCalls.filter((c) => c.startsWith('HEAD'))).toHaveLength(3)
  expect(runner.fileCalls.filter((c) => c.startsWith('PUT'))).toHaveLength(3)
  expect(runner.lastBody('PUT definitions/integration/invoices')).toEqual({
    manifest: pkg.manifest, channel: 'dev', mode: 'stage',
    artifacts: Object.entries(pkg.files).map(([file, text]) => ({ path: file, sha256: sha(text), size: Buffer.byteLength(text) })),
  })
  await expect(page.getByTestId('runner-package-row')).toHaveCount(2, { timeout: 30_000 })
  await expect(page.getByTestId('runner-package-row').filter({ hasText: 'invoices' })).toContainText('v1 staged')

  // ---- a change in one file: only that file is sent again, and the version is the next
  fs.writeFileSync(path.join(pkg.directory, 'notes.txt'), 'notes v2')
  runner.fileCalls.length = 0
  await card.getByTestId('runner-pub-folder').setInputFiles(pkg.directory)
  await expect(card.getByTestId('runner-pub-button')).toBeEnabled()
  await expect(card.getByTestId('runner-pub-done')).toHaveCount(0)   // choosing again clears the last answer
  await card.getByTestId('runner-pub-button').click()
  await expect(card.getByTestId('runner-pub-counts')).toContainText('1 file(s) sent, 2 already on the runner.', { timeout: 30_000 })
  await expect(card.getByTestId('runner-pub-summary')).toContainText('Version 2 of invoices is staged on dev')
  expect(runner.fileCalls.filter((c) => c.startsWith('PUT'))).toEqual([`PUT ${sha('notes v2').slice(0, 8)}`])

  // ---- served at once, with a note
  await card.getByTestId('runner-pub-serve').check()
  await card.getByTestId('runner-pub-note').fill('hotfix')
  await card.getByTestId('runner-pub-button').click()
  await expect(card.getByTestId('runner-pub-summary')).toContainText('is served on dev', { timeout: 30_000 })
  expect(runner.lastBody('PUT definitions/integration/invoices')).toMatchObject({ mode: 'serve', note: 'hotfix' })
  await card.getByTestId('runner-pub-serve').uncheck()

  // ---- a manifest chosen on its own that is not package/1 is named, and nothing is sent
  const wrong = path.join(pkg.directory, '..', `ddk-wrong-${Date.now()}.yaml`)
  fs.writeFileSync(wrong, 'schema: build/1\nname: invoices\n')
  await card.getByTestId('runner-pub-manifest').setInputFiles(wrong)
  await expect(card.getByTestId('runner-pub-manifest-problem')).toContainText('not package/1')
  await expect(card.getByTestId('runner-pub-button')).toBeDisabled()
  await card.getByTestId('runner-pub-manifest').setInputFiles([])
  await expect(card.getByTestId('runner-pub-manifest-read')).toContainText('package.yaml in the folder')

  // ---- the runner's refusal of the publish is shown in its words, with the step; the files it already holds are not sent again
  runner.requireSignatures = true
  runner.fileCalls.length = 0
  await card.getByTestId('runner-pub-button').click()
  await expect(card.getByTestId('runner-pub-failed')).toContainText("The runner refused the package invoices (403): This runner requires signed versions (require_signatures is on)", { timeout: 30_000 })
  expect(runner.fileCalls.filter((c) => c.startsWith('PUT'))).toEqual([])
  runner.requireSignatures = false

  // ---- a refusal of a file (a person without the role) names the file
  runner.deny = true
  fs.writeFileSync(path.join(pkg.directory, 'notes.txt'), 'notes v3')
  await card.getByTestId('runner-pub-folder').setInputFiles(pkg.directory)
  await expect(card.getByTestId('runner-pub-button')).toBeEnabled()
  await card.getByTestId('runner-pub-button').click()
  await expect(card.getByTestId('runner-pub-failed')).toContainText('The runner refused the file notes.txt (403): This needs the admin role.', { timeout: 30_000 })
  expect(outside).toEqual([])
  fs.rmSync(pkg.directory, { recursive: true, force: true })
  fs.rmSync(wrong, { force: true })
}

const FIRST = 'a1111111-1111-4111-8111-111111111111'
const GONE = 'b2222222-2222-4222-8222-222222222222'
const instanceRow = (page: Page, id: string) => page.locator(`[data-testid="runner-instance"][data-instance="${id}"]`)

/** UE11: the labels of an instance as a list, saved as a whole, with the task that requires a label leaving `waiting` when a runner gets it. */
export async function labelsStory(page: Page) {
  const outside: string[] = []
  const origin = new URL(page.url()).origin
  page.on('request', (request) => { if (/^https?:/.test(request.url()) && !request.url().startsWith(origin)) outside.push(request.url()) })
  const runner = await mockRunner(page)
  const task = page.locator('[data-testid="runner-task"][data-task="orders/prod/load"]')

  // ---- the instances: a live one (its own labels reported, one set by an administrator) and a gone one; the task that requires gpu waits and says what to do
  await page.goto(`/servers/${RUNNER}`)
  await expect(page.getByTestId('runner-instance')).toHaveCount(2)
  await expect(instanceRow(page, GONE)).toHaveAttribute('data-state', 'gone')
  await expect(instanceRow(page, FIRST).getByTestId('runner-instance-labels')).toContainText('ssd')
  await expect(task).toHaveAttribute('data-state', 'waiting')
  await expect(task.getByTestId('runner-task-needs-label')).toContainText('Requires gpu')

  // ---- the editor: the machine's labels cannot be removed; Save waits for a change and says so
  await instanceRow(page, FIRST).getByTestId('runner-labels-edit').click()
  const editor = instanceRow(page, FIRST).getByTestId('runner-labels-editor')
  await expect(editor.getByTestId('runner-label-reported')).toHaveText(['os:linux'])
  await expect(editor.getByTestId('runner-label-admin')).toHaveText(['ssdx'])
  await expect(editor.getByTestId('runner-label-remove')).toHaveCount(1)
  await expect(editor.getByTestId('runner-labels-save')).toBeDisabled()
  await expect(editor.getByTestId('runner-labels-why')).toContainText('Add or remove a label first.')

  // ---- what cannot be added is named before anything is sent
  await editor.getByTestId('runner-label-input').fill('has space')
  await expect(editor.getByTestId('runner-label-problem')).toContainText('is not a label')
  await expect(editor.getByTestId('runner-label-add')).toBeDisabled()
  await editor.getByTestId('runner-label-input').fill('os:linux')
  await expect(editor.getByTestId('runner-label-problem')).toContainText('reported by the runner itself')
  await editor.getByTestId('runner-label-input').fill('ssd')
  await expect(editor.getByTestId('runner-label-problem')).toContainText('in this list already')
  await editor.getByTestId('runner-label-input').fill('gpu')
  await expect(editor.getByTestId('runner-labels-why')).toContainText('Add the label you typed')
  await editor.getByTestId('runner-label-add').click()
  await expect(editor.getByTestId('runner-label-admin')).toHaveText(['gpux', 'ssdx'])
  await expect(editor.getByTestId('runner-labels-save')).toBeEnabled()
  expect(runner.sent['PUT instances/' + FIRST + '/labels']).toBeUndefined()

  // ---- Save sends the whole list; the instance shows the label and the task that required it leaves waiting
  await editor.getByTestId('runner-labels-save').click()
  await expect(editor.getByTestId('runner-labels-saved')).toContainText('Added gpu.')
  expect(runner.lastBody(`PUT instances/${FIRST}/labels`)).toEqual({ labels: ['gpu', 'ssd'] })
  await expect(instanceRow(page, FIRST).getByTestId('runner-instance-labels')).toContainText('gpu')
  await expect(task).not.toHaveAttribute('data-state', 'waiting', { timeout: 30_000 })
  await expect(task.getByTestId('runner-task-needs-label')).toHaveCount(0)

  // ---- removing labels: the list is sent without them, and the task waits again when the last runner loses the label
  await editor.getByTestId('runner-label-admin').filter({ hasText: 'ssd' }).getByTestId('runner-label-remove').click()
  await expect(editor.getByTestId('runner-labels-save')).toBeEnabled()
  await editor.getByTestId('runner-labels-save').click()
  await expect(editor.getByTestId('runner-labels-saved')).toContainText('Removed ssd.')
  expect(runner.lastBody(`PUT instances/${FIRST}/labels`)).toEqual({ labels: ['gpu'] })
  await editor.getByTestId('runner-label-remove').click()
  await editor.getByTestId('runner-labels-save').click()
  await expect(editor.getByTestId('runner-labels-none')).toBeVisible()
  expect(runner.lastBody(`PUT instances/${FIRST}/labels`)).toEqual({ labels: [] })
  await expect(task).toHaveAttribute('data-state', 'waiting', { timeout: 30_000 })
  await expect(task.getByTestId('runner-task-waiting')).toContainText("No live runner has the label 'gpu'")

  // ---- a runner that is gone has no labels to change
  await editor.getByTestId('runner-labels-close').click()
  await instanceRow(page, GONE).getByTestId('runner-labels-edit').click()
  const gone = instanceRow(page, GONE).getByTestId('runner-labels-editor')
  await expect(gone.getByTestId('runner-label-input')).toHaveCount(0)
  await expect(gone.getByTestId('runner-labels-why')).toContainText('This runner is gone')
  await expect(gone.getByTestId('runner-labels-save')).toBeDisabled()
  await gone.getByTestId('runner-labels-close').click()

  // ---- a refusal by role is shown in the runner's words
  runner.deny = true
  await instanceRow(page, FIRST).getByTestId('runner-labels-edit').click()
  await editor.getByTestId('runner-label-input').fill('site:oslo')
  await editor.getByTestId('runner-label-input').press('Enter')
  await editor.getByTestId('runner-labels-save').click()
  await expect(editor).toContainText('This needs the admin role.')
  expect(outside).toEqual([])
}

/**
 * The group's outbound list of a runner on its Packages page: from connecting anywhere to a list, a wrong entry named before anything is sent, a list that cuts off the runner's connection confirmed
 * first, the connection then flagged, back to anywhere, and a refusal by role in the runner's words.
 */
export async function outboundStory(page: Page) {
  const outside: string[] = []
  const origin = new URL(page.url()).origin
  page.on('request', (request) => { if (/^https?:/.test(request.url()) && !request.url().startsWith(origin)) outside.push(request.url()) })
  const runner = await mockRunner(page)
  const card = page.getByTestId('outbound-list')

  // ---- no list: the runner connects anywhere; the console it joined is added by the service, and labelled so
  await page.goto(`/servers/${RUNNER}/packages`)
  await expect(card.getByTestId('outbound-now')).toHaveText('The group has no outbound list: the Runner connects anywhere.')
  await expect(card.getByTestId('outbound-addition')).toHaveAttribute('data-destination', 'console.internal:8790')
  await expect(card.getByTestId('outbound-addition')).toContainText('added by the service')
  await expect(card.getByTestId('outbound-entries')).toHaveCount(0)

  // ---- a list: an entry with a path is named before anything is sent, and Save waits for it
  await card.getByTestId('outbound-mode-listed').check()
  await card.getByTestId('outbound-entries').fill('https://api.nuget.org/v3/index.json')
  await expect(card.getByTestId('outbound-problem')).toContainText('no path')
  await expect(card.getByTestId('outbound-save')).toBeDisabled()

  // ---- a list without the database's address: the card names the connection it cuts off and stores nothing until the administrator confirms
  await card.getByTestId('outbound-entries').fill('https://api.nuget.org\n\nssh://github.com\n')
  await expect(card.getByTestId('outbound-problem')).toHaveCount(0)
  await card.getByTestId('outbound-save').click()
  await expect(card.getByTestId('outbound-cut-off')).toHaveAttribute('data-connection', 'erp')
  expect(runner.sent['PUT outbound']).toBeUndefined()
  await card.getByTestId('outbound-confirm-cancel').click()
  await expect(card.getByTestId('outbound-confirm-ask')).toHaveCount(0)
  await card.getByTestId('outbound-save').click()
  await card.getByTestId('outbound-confirm').click()
  await expect(card.getByTestId('outbound-done')).toContainText('the Runner connects only to the listed destinations from now on')
  expect(runner.lastBody('PUT outbound')).toEqual({ entries: ['https://api.nuget.org', 'ssh://github.com'], confirm: true })
  await expect(card.getByTestId('outbound-now')).toContainText('list has 2 destinations')
  await expect(card.getByTestId('outbound-connection')).toHaveAttribute('data-connection', 'erp')

  // ---- the database's address added: nothing is cut off, so it saves at once and the connection is no longer flagged
  await card.getByTestId('outbound-entries').fill('https://api.nuget.org\nssh://github.com\ntcp://sql01.internal:1433')
  await card.getByTestId('outbound-save').click()
  await expect(card.getByTestId('outbound-done')).toBeVisible()
  expect(runner.lastBody('PUT outbound')).toEqual({ entries: ['https://api.nuget.org', 'ssh://github.com', 'tcp://sql01.internal:1433'], confirm: false })
  await expect(card.getByTestId('outbound-connection')).toHaveCount(0)

  // ---- back to connecting anywhere: the list is removed
  await card.getByTestId('outbound-mode-any').check()
  await card.getByTestId('outbound-save').click()
  await expect(card.getByTestId('outbound-done')).toContainText('the Runner connects anywhere from now on')
  expect(runner.lastBody('PUT outbound')).toEqual({ entries: null, confirm: false })
  await expect(card.getByTestId('outbound-now')).toContainText('has no outbound list')

  // ---- a refusal by role is shown in the runner's words
  runner.deny = true
  await card.getByTestId('outbound-mode-listed').check()
  await card.getByTestId('outbound-entries').fill('ssh://github.com')
  await card.getByTestId('outbound-save').click()
  await expect(card).toContainText('This needs the admin role.')
  expect(outside).toEqual([])
}

/**
 * A runner's Kerberos accounts on its Packages page: a wrong password refused in the domain's words with the password gone from the form, the account
 * made with what was typed (and nothing kept in the page), checked, its new password entered from New password, deleted after a confirmation, and a
 * refusal by role in the runner's words.
 */
export async function kerberosStory(page: Page) {
  const outside: string[] = []
  const origin = new URL(page.url()).origin
  page.on('request', (request) => { if (/^https?:/.test(request.url()) && !request.url().startsWith(origin)) outside.push(request.url()) })
  const runner = await mockRunner(page)
  const card = page.getByTestId('kerberos-accounts')

  await page.goto(`/servers/${RUNNER}/packages`)
  await expect(card.getByTestId('kerberos-none')).toBeVisible()
  await expect(card.getByTestId('kerberos-save')).toBeDisabled()

  // ---- the form names what is missing; a wrong password is refused in the domain's words, and the password does not stay in the form
  await card.getByTestId('kerberos-name').fill('etl')
  await card.getByTestId('kerberos-account').fill('svc-etl')
  await card.getByTestId('kerberos-domain').fill('corp.example.com')
  await expect(card.getByTestId('kerberos-problem')).toContainText('is not kept')
  await card.getByTestId('kerberos-password').fill('wrong')
  await card.getByTestId('kerberos-spns').fill('HTTP/app.corp.example.com')
  await card.getByTestId('kerberos-save').click()
  await expect(card).toContainText('The password of svc-etl@CORP.EXAMPLE.COM is not right.')
  await expect(card.getByTestId('kerberos-password')).toHaveValue('')
  await expect(card.getByTestId('kerberos-name')).toHaveValue('etl')

  // ---- the right password makes the account; the form is cleared and the list shows it, never a key
  await card.getByTestId('kerberos-password').fill('Domain-pass-1')
  await card.getByTestId('kerberos-save').click()
  const row = card.getByTestId('kerberos-row')
  await expect(row).toHaveAttribute('data-name', 'etl')
  await expect(row).toContainText('svc-etl@CORP.EXAMPLE.COM')
  await expect(row).toContainText('HTTP/app.corp.example.com')
  await expect(row).toContainText('key version 3')
  await expect(row.getByTestId('kerberos-expiry')).toContainText('expires 2027-03-01')
  expect(runner.lastBody('PUT kerberos/accounts/etl')).toEqual({ account: 'svc-etl', domain: 'corp.example.com', password: 'Domain-pass-1', kdcs: [], spns: ['HTTP/app.corp.example.com'] })
  await expect(card.getByTestId('kerberos-password')).toHaveValue('')
  await expect(card.getByTestId('kerberos-name')).toHaveValue('')

  // ---- Check signs in with the stored key and says so
  await row.getByTestId('kerberos-check').click()
  await expect(row.getByTestId('kerberos-check-result')).toHaveAttribute('data-ok', 'true')
  await expect(row.getByTestId('kerberos-check-result')).toContainText('version 3')

  // ---- New password fills the form with the account's fields and no password
  await row.getByTestId('kerberos-renew').click()
  await expect(card.getByTestId('kerberos-name')).toHaveValue('etl')
  await expect(card.getByTestId('kerberos-account')).toHaveValue('svc-etl')
  await expect(card.getByTestId('kerberos-spns')).toHaveValue('HTTP/app.corp.example.com')
  await expect(card.getByTestId('kerberos-password')).toHaveValue('')

  // ---- Delete asks first, and Keep it keeps it
  await row.getByTestId('kerberos-remove').click()
  await expect(row.getByTestId('kerberos-remove-ask')).toContainText('connections that name etl stop signing in')
  await row.getByTestId('kerberos-remove-cancel').click()
  await row.getByTestId('kerberos-remove').click()
  await row.getByTestId('kerberos-remove-go').click()
  await expect(card.getByTestId('kerberos-none')).toBeVisible()
  expect(runner.kerberos.size).toBe(0)

  // ---- a refusal by role is shown in the runner's words
  runner.deny = true
  await card.getByTestId('kerberos-password').fill('Domain-pass-1')
  await card.getByTestId('kerberos-save').click()
  await expect(card).toContainText('This needs the admin role.')
  expect(outside).toEqual([])
}
