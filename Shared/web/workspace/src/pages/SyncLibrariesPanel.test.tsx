import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { MemoryRouter } from 'react-router-dom'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { LibraryValidationView, SyncLibrariesPanel } from './SyncLibrariesPanel'
import type { BuildSummary, LibraryValidation } from '../api'
import type { RunAnswer } from '../authoringReads'
import type { DeployBody } from '../deploys'
import { runTaskOnRunner, type RunnerTaskCalls } from '../scriptTestOnRunner'
import { LIBRARY_VALIDATE_TASK, driverInstallBody, libraryInstallBody, validationLine, versionProblem } from '../syncLibraries'

const paths = ['config/connections/crm.yaml', 'config/connections/dw.yaml', 'libraries/MySqlConnector/library.csx']

const panel = (canWrite: boolean) => renderToStaticMarkup(
  <MemoryRouter><QueryClientProvider client={new QueryClient()}>
    <SyncLibrariesPanel project="orders-set" id="draft" paths={paths} canWrite={canWrite} />
  </QueryClientProvider></MemoryRouter>,
)

describe('installing a library or a driver into a Sync draft', () => {
  it('sends the packages typed, pinned to one exact version, with the library\'s own id when one is typed', () => {
    expect(libraryInstallBody('mysql-connector', '2.4.0', '')).toEqual({ packages: ['mysql-connector'], version: '2.4.0' })
    expect(libraryInstallBody('Oracle.ManagedDataAccess.Core, Extra.Package', '23.6.0', 'Oracle')).toEqual({ packages: ['Oracle.ManagedDataAccess.Core', 'Extra.Package'], version: '23.6.0', id: 'Oracle' })
  })
  it('refuses a form with no package, no version, a range or a malformed id, in words', () => {
    expect(libraryInstallBody('', '1.0.0', '')).toContain('Name a package')
    expect(libraryInstallBody('mysql-connector', '', '')).toContain('never "latest"')
    expect(libraryInstallBody('mysql-connector', '[2.0,3.0)', '')).toContain('not one exact version')
    expect(libraryInstallBody('../evil', '1.0.0', '')).toContain('is not a package id')
    expect(versionProblem('5.2.2')).toBeNull()
    expect(versionProblem('1.0.0-beta.1')).toBeNull()
  })
  it('sends a descriptor driver from a template or the minimal one, and a compiled driver only with its package and type', () => {
    const empty = { id: 'legacy', version: '1.0.0', template: '', library: '', package: '', driverType: '' }
    expect(driverInstallBody(empty)).toEqual({ id: 'legacy', version: '1.0.0' })
    expect(driverInstallBody({ ...empty, template: 'sqlite', library: 'sqlite' })).toEqual({ id: 'legacy', version: '1.0.0', template: 'sqlite', library: 'sqlite' })
    expect(driverInstallBody({ ...empty, package: 'Acme.Driver', driverType: 'Acme.Driver.AcmeDriver' })).toEqual({ id: 'legacy', version: '1.0.0', package: 'Acme.Driver', driver_type: 'Acme.Driver.AcmeDriver' })
    expect(driverInstallBody({ ...empty, package: 'Acme.Driver' })).toContain('both its package and its driver type')
    expect(driverInstallBody({ ...empty, id: '' })).toContain("driver's id")
  })
  it('offers the install forms and the validation against the draft\'s connections to an author only', () => {
    const author = panel(true)
    expect(author).toContain('wsp-new-library')
    expect(author).toContain('wsp-new-driver')
    expect(author).toMatch(/<option value="crm"[^>]*>crm<\/option>/)
    expect(author).toMatch(/<option value="dw"[^>]*>dw<\/option>/)
    const viewer = panel(false)
    expect(viewer).not.toContain('wsp-new-library')
    expect(viewer).not.toContain('wsp-new-driver')
  })
})

describe('a library validated on a Runner', () => {
  const place = { workspaceServer: 'ws-1', project: 'orders-set', workspace: 'draft', runner: 'r-1', channel: 'dev' }
  const answer: LibraryValidation = { library: 'MySqlConnector', connection: 'dw', ok: true, stagingProvider: 'mysql-load-data', writer: 'mysql-upsert', rowsWritten: 3, message: null }
  const summary = (status: string, message: string | null = null): BuildSummary => ({ id: 'b-3', workspace: 'draft', status, commit: null, requested_by: 'ana', message, requested: '', started: null, finished: null })
  const runAnswer = (state: RunAnswer<LibraryValidation>['state'], extra: Partial<RunAnswer<LibraryValidation>> = {}): RunAnswer<LibraryValidation> =>
    ({ state, run_id: 'r-7', runner: 'r-1', runner_name: 'jobs', channel: 'dev', production: false, link: '/servers/r-1/runs/r-7', ...extra })
  const fake = (over: Partial<RunnerTaskCalls<LibraryValidation>> = {}) => {
    const said: string[] = []
    const deployed: DeployBody[] = []
    const asked: Record<string, string>[] = []
    const builds = [summary('running'), summary('succeeded')]
    const calls: RunnerTaskCalls<LibraryValidation> = {
      requestBuild: async () => builds.shift()!,
      build: async () => ({ build: builds.shift()!, result: null }),
      deploy: async (body) => { deployed.push(body); return { steps: [], deployed: {} as never, deploy: { id: 'dep-1', version: 4 } as never } },
      answer: async (_d, task, inputs) => { said.push(task); asked.push(inputs); return runAnswer('running') },
      followAnswer: async () => runAnswer('done', { answer }),
      wait: async () => {},
      ...over,
    }
    return { calls, said, deployed, asked }
  }

  it('builds the draft, stages it without serving it, runs library-validate with the library and the connection, and answers what was staged and written', async () => {
    const { calls, said, deployed, asked } = fake()
    const done = await runTaskOnRunner(calls, place, LIBRARY_VALIDATE_TASK, { library: 'MySqlConnector', connection: 'dw' }, 'Validation of the library MySqlConnector on dw', 'The validation', 'the library was not validated', () => {})
    expect(deployed.map((d) => [d.channel, d.serve, d.note])).toEqual([['dev', false, 'Validation of the library MySqlConnector on dw']])
    expect(said).toEqual(['library-validate'])
    expect(asked).toEqual([{ library: 'MySqlConnector', connection: 'dw' }])
    expect(validationLine(done.answer)).toBe('MySqlConnector works on dw: mysql-load-data staged and mysql-upsert wrote 3 row(s) in a scratch table, which was dropped again.')
  })
  it('says why a library did not work, and why nothing ran when the draft does not build', async () => {
    expect(validationLine({ ...answer, ok: false, stagingProvider: null, writer: null, rowsWritten: 0, message: "Could not open connection 'dw': login failed" })).toBe("MySqlConnector did not work on dw: Could not open connection 'dw': login failed")
    const failed = fake({ requestBuild: async () => summary('failed', 'config/connections/dw.yaml: no engine') })
    await expect(runTaskOnRunner(failed.calls, place, LIBRARY_VALIDATE_TASK, {}, 'n', 'The validation', 'the library was not validated', () => {})).rejects.toThrow('did not build, so the library was not validated: config/connections/dw.yaml: no engine')
    expect(failed.deployed).toEqual([])
  })
  it('shows the verdict with the run on the Runner', () => {
    const html = renderToStaticMarkup(<MemoryRouter><LibraryValidationView run={{ answer, run_id: 'r-7', link: '/servers/r-1/runs/r-7', runner_name: 'jobs', channel: 'dev', build: 'b-3', version: 4 }} /></MemoryRouter>)
    expect(html).toContain('data-ok="true"')
    expect(html).toContain('Build b-3, version 4 in dev')
    expect(html).toContain('wsp-library-run-link')
  })
})
