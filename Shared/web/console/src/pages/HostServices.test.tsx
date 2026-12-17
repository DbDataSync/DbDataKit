import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { checkWords, HostServicesView, HostUpgradeView, workWords, type HostServiceRow, type HostServicesData, type HostUpgradeActions, type HostUpgradeData } from './HostServices'

const row = (over: Partial<HostServiceRow>): HostServiceRow => ({ service: 'runner', image: null, digest: null, status: 'running', containerState: 'running', health: 'healthy', problem: null, ...over })

const refused = "The gateway's host folder /var/lib/dbdatakit/services/gateway has mode 0777, which lets other accounts write in it"
const data: HostServicesData = {
  underHost: true,
  problem: null,
  services: [
    row({ service: 'console', image: 'ghcr.io/example/dbdatakit-console@sha256:11aa', digest: 'sha256:11aa' }),
    row({ service: 'gateway', image: 'ghcr.io/example/dbdatakit-gateway@sha256:22bb', digest: 'sha256:22bb', status: 'refused', containerState: null, health: null, problem: refused }),
    row({ service: 'runner', image: 'ghcr.io/example/dbdatakit-runner@sha256:33cc', digest: 'sha256:33cc', status: 'unhealthy', health: 'unhealthy' }),
  ],
}

const html = (d: HostServicesData | undefined) => renderToStaticMarkup(<HostServicesView data={d} />)

describe('what the host runs', () => {
  it('lists each service with its digest, its state and a refused folder', () => {
    const text = html(data)

    expect(text).toContain('data-service="console"')
    expect(text).toContain('sha256:11aa')
    expect(text).toContain('data-service="gateway" data-status="refused"')
    expect(text).toContain('/var/lib/dbdatakit/services/gateway has mode 0777, which lets other accounts write in it')
    expect(text).toContain('data-service="runner" data-status="unhealthy"')
  })

  it('changes nothing: it has no button, field or form', () => {
    const text = html(data)

    expect(text).not.toContain('<button')
    expect(text).not.toContain('<input')
    expect(text).not.toContain('<form')
  })

  it('says so when the console runs outside a host', () => {
    expect(html({ underHost: false, problem: null, services: [] })).toContain('data-testid="host-services-outside"')
  })

  it('names why the host could not be asked', () => {
    const text = html({ underHost: true, problem: 'the endpoint did not answer', services: [] })

    expect(text).toContain('data-testid="host-services-problem"')
    expect(text).not.toContain('host-services-table')
  })

  it('says the checks passed once the host started the container', () => {
    expect(checkWords(row({}))).toBe('passed')
    expect(checkWords(row({ containerState: null }))).toBe('not checked yet')
    expect(checkWords(row({ problem: refused }))).toBe(refused)
  })
})

const upgrade = (over: Partial<HostUpgradeData>): HostUpgradeData => ({ allowed: true, why: null, wayBack: null, wayBackProblem: null, running: null, last: null, ...over })
const actions: HostUpgradeActions = { upgrade: () => {}, rollback: () => {}, finish: () => {}, busy: false }
const upgradeHtml = (u: HostUpgradeData | null, a?: HostUpgradeActions, over: Partial<HostServicesData> = {}) =>
  renderToStaticMarkup(<HostUpgradeView data={{ ...data, upgrade: u, ...over }} actions={a} />)
const wayBack = {
  release: '2026.12.20.900',
  taken: '2026-12-20T09:12:00.0000000+00:00',
  state: 'dbdatakit_before_upgrade',
  images: [{ service: 'console', before: 'ghcr.io/example/dbdatakit-console@sha256:11aa', after: 'ghcr.io/example/dbdatakit-console@sha256:44dd' }],
}

describe('the host\'s upgrades', () => {
  it('shows the way back with each image it changed, and offers an administrator its rollback', () => {
    const text = upgradeHtml(upgrade({ wayBack }), actions)

    expect(text).toContain('the upgrade to release 2026.12.20.900, taken at 2026-12-20 09:12 UTC')
    expect(text).toContain('dbdatakit_before_upgrade')
    expect(text).toContain('sha256:11aa')
    expect(text).toContain('sha256:44dd')
    expect(text).toContain('data-testid="host-upgrade-rollback"')
    expect(text).toContain('data-testid="host-upgrade-finish"')
    expect(text).toContain('data-testid="host-upgrade-form"')
  })

  it('only shows to a person who is not an administrator', () => {
    const text = upgradeHtml(upgrade({ wayBack }))

    expect(text).toContain('data-testid="host-upgrade-wayback"')
    expect(text).not.toContain('<button')
    expect(text).not.toContain('<form')
  })

  it('names why the host refuses upgrades from the console, and offers none', () => {
    const why = 'the state database is on an external server, whose way back the host keeps through an administrator\'s login given on the machine'
    const text = upgradeHtml(upgrade({ allowed: false, why }), actions)

    expect(text).toContain('data-testid="host-upgrade-why"')
    expect(text).toContain('external server')
    expect(text).not.toContain('<form')
  })

  it('offers nothing while the host runs work, and says how the last one ended', () => {
    const running = upgradeHtml(upgrade({ wayBack, running: { action: 'release', version: '2026.12.20.900', since: '2026-12-20T09:10:00Z' } }), actions)
    expect(running).toContain('The host runs the upgrade to release 2026.12.20.900')
    expect(running).toMatch(/<button[^>]*disabled=""[^>]*data-testid="host-upgrade-rollback"/)

    const failed = upgradeHtml(upgrade({ last: { action: 'rollback', version: '2026.12.20.900', finished: '2026-12-20T09:20:00Z', problem: 'the snapshot is gone' } }), actions)
    expect(failed).toContain('data-outcome="failed"')
    expect(failed).toContain('The host could not run the rollback of the upgrade to release 2026.12.20.900: the snapshot is gone')

    const kept = 'The state container stays on ghcr.io/example/dbdatakit-state@sha256:2a3f, PostgreSQL 17: the release\'s state image is PostgreSQL 18'
    const noted = upgradeHtml(upgrade({ last: { action: 'release', version: '2026.12.20.900', finished: '2026-12-20T09:20:00Z', problem: null, note: kept } }), actions)
    expect(noted).toContain('data-outcome="ok"')
    expect(noted).toContain('data-testid="host-upgrade-note"')
    expect(noted).toContain('PostgreSQL 18')
  })

  it('names why the host could not be asked, and shows nothing outside a host', () => {
    expect(upgradeHtml(null, actions, { upgradeProblem: "the host API has no call 'upgrade'" })).toContain('data-testid="host-upgrade-problem"')
    expect(upgradeHtml(upgrade({}), actions, { underHost: false })).toBe('')
  })

  it('words each piece of work', () => {
    expect(workWords('release', '1.2')).toBe('the upgrade to release 1.2')
    expect(workWords('rollback', '1.2')).toBe('the rollback of the upgrade to release 1.2')
    expect(workWords('finish', '1.2')).toBe('the finish of the upgrade to release 1.2')
  })
})

describe('the release the host runs', () => {
  const commit = '26d16513386ffaa790b1c32f927544f1322e4194'
  const url = `https://github.com/DbDataSync/DbDataKit/commit/${commit}`

  it('marks a running service whose image no release attests as an unreleased build', () => {
    const text = html({ ...data, services: [row({ service: 'console', build: 'unreleased console build' }), row({ service: 'runner' })] })

    expect(text).toContain('unreleased console build')
    expect(text.match(/host-service-build/g)).toHaveLength(1)
  })

  it('names the release the services run with a link to its commit, and the commits the machine also trusts', () => {
    const text = upgradeHtml(upgrade({
      release: { version: '2026.12.14.1200', commit, commitUrl: url, byListedCommit: true },
      trust: { signer: 'the release workflow on refs/heads/main', commits: [{ commit, commitUrl: url }] },
      wayBack: { ...wayBack, commit, commitUrl: url },
      last: { action: 'release', version: '2026.12.20.900', finished: '2026-12-20T09:13:00Z', problem: null, commit, commitUrl: url },
    }))

    expect(text).toContain('The services run release 2026.12.14.1200 (commit <a href="' + url + '"')
    expect(text).toContain('>26d16513386f</a>')
    expect(text).toContain('which this machine trusts because its settings list that commit')
    expect(text).toContain('data-testid="host-trust"')
    expect(text).toContain('Besides the release workflow on refs/heads/main, this machine trusts releases built at')
    expect(text).toContain('the upgrade to release 2026.12.20.900 (commit <a')
    expect(text).toContain('The host ran the upgrade to release 2026.12.20.900 (commit <a')
  })

  it('says when no release the host holds names the images, and shows no extra trust without listed commits', () => {
    const text = upgradeHtml(upgrade({ release: null, trust: { signer: 'w', commits: [] } }))

    expect(text).toContain('No release this host holds names every image the services run.')
    expect(text).not.toContain('host-trust')
  })
})
