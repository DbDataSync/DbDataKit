import { expect, test } from '@playwright/test'
import { signInNewAdmin } from './people'
import { PRODUCT } from '../../../../Shared/web/shell/src/products'

// The console's Restore screens on the real console: its own report and the definitions come from the console; a Runner under the host and a Gateway
// that stopped answering are added to that answer in the page, so the story needs no other server and takes no port. It signs in a new administrator,
// so it sorts after `first-run` and `identity-home`.

const host = {
  machine: {
    name: 'srv-1', settings_file: '/etc/dbdatakit/host.yaml', platform: 'docker', folders: '/etc/dbdatakit',
    master_key: { folder: '/etc/dbdatakit/host-keys', protection: 'file', rotated: null }, network: 'relay', egress: null, runtime: null,
    state: { engine: 'postgres', connection: 'Host=state;Port=5432;Database=dbdatakit', container: { image: 'postgres@sha256:8', volume: 'dbdatakit-state' } },
    rollback_folder: '/etc/dbdatakit/rollback', releases: 'https://example.test/releases', trusted_release_commits: [],
  },
  services: [{ service: 'runner', image: 'runner@sha256:1', host_folder: '/etc/dbdatakit/runner', data_mount: '/data', volume: PRODUCT.runner, volume_mount: '/volume', publish: [], outbound: [] }],
}

const report = (service: string, product: string, reportedAt: string, underHost: boolean) => ({
  service, product, version: '1.0.0', instance_id: `${service}-1`, machine: 'srv-1', reported_at: reportedAt,
  bootstrap: [{ name: 'data folder', value: '/data', note: null }, { name: 'settings file', value: `/data/${service}.yaml`, note: null }],
  host: underHost ? host : null, host_problem: null,
  keys: [
    { kind: 'service-key-ring', name: 'the key ring of its secret store', where: '/volume/secrets/keys', machine_path: underHost ? `volume dbdatakit-${service}: secrets/keys` : null, protection: 'wrapped by the host', rotated: '2026-11-01T00:00:00Z', expires: null, covered: null, note: null },
    { kind: 'service-certificate', name: 'its certificate', where: '/volume/tls.pfx', machine_path: null, protection: 'a PFX', rotated: '2026-01-01T00:00:00Z', expires: '2099-01-01T00:00:00Z', covered: null, note: null },
  ],
  configuration: [
    { kind: 'settings-file', name: 'its settings file', paths: [{ path: `/data/${service}.yaml`, machine_path: underHost ? `/etc/dbdatakit/${service}/${service}.yaml` : null }], commit: null, note: null },
    { kind: 'config-copy', name: 'its copy of the central configuration', paths: [{ path: '/volume/config', machine_path: underHost ? `volume dbdatakit-${service}: config` : null }], commit: null, note: null },
  ],
  state: { engine: 'postgres', connection: 'Host=state;Username=dbdatakit_runner;Password=secret:dbdatakit:server:state:host', from: 'the settings file', modules: ['runs'], backup: { directory: '/volume/backups', machine_path: `volume dbdatakit-${service}: backups`, every_hours: 24, keep: 7, last: new Date().toISOString(), last_outcome: 'succeeded' }, problem: null },
})

const others = [
  { id: 'runner-a', name: 'runner-a', product: PRODUCT.runner, reachable: true, stale: false, problem: null, report: report('runner', PRODUCT.runner, new Date().toISOString(), true),
    config_copy: { keeps_copy: true, expected: 'b2c3d4e5f6a7b8c9', held: 'a1b2c3d4e5f6a7b8', behind: true, checked_at: new Date().toISOString(), problem: null, block: null } },
  { id: 'gateway-down', name: 'gateway-down', product: PRODUCT.gateway, reachable: false, stale: true, problem: 'It does not answer: connection refused.', report: report('gateway', PRODUCT.gateway, '2026-12-01T08:00:00Z', false) },
]

test('an administrator sees what restoring each server depends on, area by area, and a server that stopped answering from its last report', async ({ page, context, baseURL }) => {
  await page.setViewportSize({ width: 1440, height: 900 })
  await signInNewAdmin(page, context, baseURL!, 'Restore Tester', `restore-${Date.now()}@example.com`)
  // the console's own answer, with the two servers after its own report
  await page.route(/\/api\/recovery$/, async (route) => {
    const response = await route.fetch()
    const answer = await response.json()
    await route.fulfill({ response, body: JSON.stringify({ ...answer, servers: [answer.servers[0], ...others] }) })
  })

  await page.goto('/')
  await page.getByTestId('rail-restore').click()
  await expect.poll(() => new URL(page.url()).pathname).toBe('/restore')
  const rows = page.getByTestId('restore-server')
  await expect(rows).toHaveCount(3)
  await expect(rows.first()).toContainText('this console')
  const down = page.locator('[data-testid="restore-server"][data-server="gateway-down"]')
  await expect(down.getByTestId('restore-stale')).toBeVisible()
  await expect(down.getByTestId('restore-findings')).toContainText('It does not answer now; shown as it reported on 2026-12-01 08:00 UTC.')

  // Bootstrap: the console's own items, and the Runner's with the host's report of the machine and the Runner
  await page.getByTestId('restore-tab-bootstrap').click()
  await expect(page.locator('[data-testid="restore-bootstrap"][data-server="console"] [data-testid="restore-bootstrap-item"][data-name="settings file"]')).toBeVisible()
  const runnerBootstrap = page.locator('[data-testid="restore-bootstrap"][data-server="runner-a"]')
  await expect(runnerBootstrap.getByTestId('restore-host-report')).toContainText("The host's report")
  await expect(runnerBootstrap.locator('[data-testid="restore-host-section"][data-heading="machine"]')).toContainText('/etc/dbdatakit/host.yaml')
  await expect(runnerBootstrap.locator('[data-testid="restore-host-section"][data-heading="runner"]')).toContainText('/etc/dbdatakit/runner')
  await expect(page.locator('[data-testid="restore-bootstrap"][data-server="gateway-down"]').getByTestId('restore-no-host')).toBeVisible()

  // Configuration: rolled up by kind, the central kind marked; opening it shows the files on each machine
  await page.getByTestId('restore-tab-configuration').click()
  const central = page.locator('[data-testid="restore-config-kind"][data-kind="config-copy"]')
  await expect(central.getByTestId('restore-central')).toBeVisible()
  await expect(central.getByTestId('restore-path')).toHaveCount(0)
  await central.getByTestId('restore-config-toggle').click()
  const runnerCopy = central.locator('[data-testid="restore-config-entry"][data-server="runner-a"]')
  await expect(runnerCopy.getByTestId('restore-path')).toContainText('volume dbdatakit-runner: config')
  // the commit the Runner's copy holds, marked behind the newest commit of its configuration folder
  await expect(runnerCopy.getByTestId('restore-commit')).toContainText("commit held: a1b2c3d4e5; behind: its configuration folder's newest commit is b2c3d4e5f6")
  await expect(runnerCopy.getByTestId('restore-commit')).toHaveAttribute('data-behind', 'true')
  await runnerCopy.getByTestId('restore-config-server').click()
  await expect.poll(() => new URL(page.url()).pathname).toBe('/restore/configuration/runner-a')
  await expect(page.getByTestId('restore-config-detail')).toContainText('/etc/dbdatakit/runner/runner.yaml')
  await expect(page.getByTestId('rail-restore')).toHaveClass(/\bactive\b/)

  // Keys and certificates: what is lost with each kind, from the console's one definition, and the machine's master key once
  await page.getByTestId('restore-tab-keys').click()
  const ring = page.locator('[data-testid="restore-key-kind"][data-kind="service-key-ring"]')
  await expect(ring.getByTestId('restore-key-lost')).toContainText('every secret in the store is lost')
  await expect(ring.getByTestId('restore-key-rotation')).toContainText('secret rotate-key')
  await expect(ring.locator('[data-testid="restore-key"][data-server="runner-a"]')).toBeVisible()
  await expect(ring.locator('[data-testid="restore-key"][data-server="gateway-down"]').getByTestId('restore-stale')).toBeVisible()
  const master = page.locator('[data-testid="restore-key-kind"][data-kind="host-master-key"]')
  await expect(master.getByTestId('restore-key')).toHaveCount(1)
  await expect(master.getByTestId('restore-key-rotated')).toHaveText('never')

  // State: each server's engine and backup, each opening its STATE panel
  await page.getByTestId('restore-tab-state').click()
  const runnerState = page.locator('[data-testid="restore-state-row"][data-server="runner-a"]')
  await expect(runnerState).toHaveAttribute('data-backup', 'ok')
  await expect(runnerState.getByTestId('restore-state-open')).toHaveAttribute('href', '/state/runner-a')

  // Files: the console's list of every file and folder the suite keeps, each with its backup kind, the signer's records in the host's folder
  await page.getByTestId('restore-tab-files').click()
  await expect(page.locator('[data-testid="restore-backup-kind"][data-kind="keys"]')).toContainText('dbdatakit key export')
  const signer = page.locator('[data-testid="restore-files"][data-owner="signer"]')
  await expect(signer.getByTestId('restore-file').filter({ has: page.getByTestId('restore-file-path').getByText('records/signer-records.json', { exact: true }) })).toHaveAttribute('data-kind', 'keys')
  await expect(page.locator('[data-testid="restore-files"][data-owner="host"]').getByTestId('restore-file').filter({ has: page.getByTestId('restore-file-path').getByText('host.yaml', { exact: true }) })).toHaveAttribute('data-kind', 'configuration')
})
