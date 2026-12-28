import { useMemo, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Link as ConsoleLink } from 'react-router-dom'
import { ErrorBanner, isProduction, PRODUCT, useReleaseChannels } from '@dbdatakit/shell'
import { workspaceApi, type CheckDiagnostic, type LibraryValidation, type ToolAnswer } from '../api'
import { authoringReadApi } from '../authoringReads'
import { deployApi, useDeployOn, useHostedServer, useRunnerVersion } from '../deploys'
import { filesKey, findingsKey } from '../draft'
import { channelProblem, defaultRunnerTaskPlace, runTaskOnRunner, type RunnerTaskCalls, type RunnerTaskRun, type RunnerTaskPhase } from '../runnerTask'
import { connectionsOf } from '../syncSchemas'
import { LIBRARY_VALIDATE_TASK, driverInstallBody, libraryInstallBody, validationLine } from '../syncLibraries'
import { ReadsProduction, RunnerWarning } from './ProductionReadWarning'

const findingLine = (d: CheckDiagnostic) => `${d.file ? `${d.file} ` : ''}${d.code}: ${d.message}`

/** The servers a validation calls: the Workspace server builds (through the console's relay), the console stages and runs. */
const calls: RunnerTaskCalls<LibraryValidation> = {
  requestBuild: workspaceApi.requestBuild,
  build: workspaceApi.build,
  deploy: deployApi.deploy,
  answer: (deploy, task, inputs) => authoringReadApi.answer<LibraryValidation>(deploy, task, inputs),
  followAnswer: (deploy, run) => authoringReadApi.followAnswer<LibraryValidation>(deploy, run),
  wait: (ms) => new Promise((resolve) => setTimeout(resolve, ms)),
}

const PHASE_WORDS: Record<RunnerTaskPhase, string> = { building: 'Building the draft...', staging: 'Staging the build...', running: 'Validating...' }

/** A refused answer of the Workspace server as an error the banner shows, or the answer itself. */
async function answered<T>(call: Promise<ToolAnswer<T>>): Promise<T | null> {
  const answer = await call
  if (!answer.ok) throw new Error(answer.diagnostics.map(findingLine).join(' ') || 'The Workspace server refused it.')
  return answer.data
}

/** What a validation on a Runner answered, with its run. */
export function LibraryValidationView({ run }: { run: RunnerTaskRun<LibraryValidation> }) {
  return (
    <div data-testid="wsp-library-result" data-ok={String(run.answer.ok)}>
      <div className={run.answer.ok ? 'hint' : 'error'} data-testid="wsp-library-verdict">{validationLine(run.answer)}</div>
      <div className="hint">Build {run.build}{run.version != null ? `, version ${run.version}` : ''} in {run.channel}: <ConsoleLink to={run.link} data-testid="wsp-library-run-link">the run on {run.runner_name}</ConsoleLink></div>
    </div>
  )
}

/**
 * The Libraries tab of a Sync project's workspace: the draft's libraries (`libraries/`) and drivers (`drivers/`), installed, restored and removed by the Workspace server with Sync's own code, and the validation of a
 * library against one of the draft's connections, which needs a login and so runs on a Runner: the saved draft is built, staged in the channel picked through the console (production shows a warning first), and
 * the set's task `library-validate` stages and writes a few generated rows through the connection's driver there. An install or a removal changes the draft's files at once, as **New file** does.
 * Design: docs/authoring-metadata.md#a-librarys-validation-runs-on-a-runner
 */
export function SyncLibrariesPanel({ project, id, paths, canWrite }: { project: string; id: string; paths: readonly string[]; canWrite: boolean }) {
  const client = useQueryClient()
  const libraries = useQuery({ queryKey: ['workspace', 'sync-libraries', project, id], queryFn: () => answered(workspaceApi.syncLibraries(project, id)), retry: false })
  const drivers = useQuery({ queryKey: ['workspace', 'sync-drivers', project, id], queryFn: () => answered(workspaceApi.syncDrivers(project, id)), retry: false })
  const refresh = async () => {
    await client.invalidateQueries({ queryKey: ['workspace', 'sync-libraries', project, id] })
    await client.invalidateQueries({ queryKey: ['workspace', 'sync-drivers', project, id] })
    await client.invalidateQueries({ queryKey: filesKey(project, id) })
    await client.invalidateQueries({ queryKey: findingsKey(project, id) })
    await client.invalidateQueries({ queryKey: ['workspace', 'changes', project, id] })
  }
  const write = useMutation({ mutationFn: (call: () => Promise<unknown>) => call(), onSuccess: refresh })

  const [packages, setPackages] = useState('')
  const [version, setVersion] = useState('')
  const [as, setAs] = useState('')
  const library = libraryInstallBody(packages, version, as)
  const [driver, setDriver] = useState({ id: '', version: '', template: '', library: '', package: '', driverType: '' })
  const driverBody = driverInstallBody(driver)

  const connections = connectionsOf(paths)
  const [connection, setConnection] = useState('')
  const chosenConnection = connection || connections[0] || ''
  const [phase, setPhase] = useState<RunnerTaskPhase | null>(null)
  const server = useHostedServer()
  const newest = useRunnerVersion(project, id)
  const servers = useQuery({ queryKey: ['console', 'servers'], queryFn: deployApi.servers, enabled: server !== null, staleTime: 10_000 })
  const runners = useMemo(() => (servers.data ?? []).filter((s) => s.product === PRODUCT.runner).sort((a, b) => a.name.localeCompare(b.name)), [servers.data])
  const [chosen, setChosen] = useState<{ runner?: string; channel?: string }>({})
  const releaseChannels = useReleaseChannels()
  const fallback = defaultRunnerTaskPlace(newest.data ?? null, runners)
  const runner = chosen.runner ?? fallback?.runner ?? ''
  const channel = chosen.channel ?? fallback?.channel ?? ''
  const where = server === null ? 'A library is validated on a Runner through the console: open this draft from the console.'
    : runner === '' ? (servers.isLoading ? null : 'The console has no Runner to validate a library on.')
    : chosenConnection === '' ? 'The draft has no connection to validate a library against.'
    : channelProblem(channel)
  const [validated, setValidated] = useState<string | null>(null)
  // the deploy the validation runs: what it staged, or else the newest one of the set on the channel, so the warning can be read before anything is staged
  const [staged, setStaged] = useState<string | null>(null)
  const previous = useDeployOn(project, id, runner, channel)
  // what the Runner warned of when it queued the newest validation
  const [warning, setWarning] = useState<string | null>(null)
  const validate = useMutation<RunnerTaskRun<LibraryValidation>, Error, string>({
    mutationFn: (name) => {
      setValidated(name)
      setWarning(null)
      return runTaskOnRunner(calls, { workspaceServer: server!, project, workspace: id, runner, channel }, LIBRARY_VALIDATE_TASK, { library: name, connection: chosenConnection },
        `Validation of the library ${name} on ${chosenConnection}`, 'The validation', 'the library was not validated', setPhase, { onStaged: setStaged, onQueued: setWarning })
    },
    onSettled: () => setPhase(null),
  })

  return (
    <div data-testid="wsp-libraries">
      <div className="hint" style={{ marginBottom: 6 }}>
        Libraries (NuGet packages in <span className="mono">libraries/</span>) and drivers (<span className="mono">drivers/</span>) of this draft. An install writes the library's files into the draft and restores its
        store on the Workspace server; the store (<span className="mono">lib/</span>) is not kept in git. A validation builds the saved draft, stages it on a Runner in the channel you pick, and stages and writes a few
        generated rows through the connection's driver there, with the login the channel binds.
      </div>

      <h4 style={{ margin: '8px 0 4px' }}>Libraries</h4>
      {libraries.data?.libraries.length === 0 && <div className="hint" data-testid="wsp-libraries-none">No library yet.</div>}
      {libraries.data?.libraries.map((l) => (
        <div key={l.id} className="grid-row" style={{ gap: 8, flexWrap: 'wrap' }} data-testid="wsp-library" data-id={l.id}>
          <span className="mono">{l.id}</span>
          <span className="hint mono">{l.packages.map((p) => `${p.id} ${p.version}`).join(', ')}</span>
          <span className="hint" data-testid="wsp-library-state">{l.problem ? `unreadable: ${l.problem}` : l.restored ? 'restored' : 'not restored on the server'}</span>
          {canWrite && <button type="button" className="btn" disabled={write.isPending} data-testid="wsp-library-restore" onClick={() => write.mutate(() => answered(workspaceApi.restoreSyncLibraries(project, id, l.id)))}>Restore</button>}
          <button type="button" className="btn" disabled={!canWrite || validate.isPending || where !== null} title={!canWrite ? 'Validating builds and stages the draft: it needs the author role.' : where ?? undefined}
            data-testid="wsp-library-validate" onClick={() => validate.mutate(l.id)}>{validate.isPending && validated === l.id ? 'Validating...' : 'Validate'}</button>
          {canWrite && <button type="button" className="btn" disabled={write.isPending} data-testid="wsp-library-remove" onClick={() => write.mutate(() => answered(workspaceApi.uninstallSyncLibrary(project, id, l.id)))}>Remove</button>}
        </div>
      ))}
      <div className="row" style={{ gap: 8, alignItems: 'center', margin: '8px 0', flexWrap: 'wrap' }}>
        <label className="row" style={{ gap: 4 }}>against
          <select className="input" aria-label="Connection" value={chosenConnection} onChange={(e) => setConnection(e.target.value)} data-testid="wsp-library-connection">
            {connections.map((c) => <option key={c} value={c}>{c}</option>)}
          </select>
        </label>
        {server !== null && runners.length > 0 && (
          <>
            <label className="row" style={{ gap: 4 }}>on
              <select className="input" aria-label="Runner" value={runner} onChange={(e) => { setChosen({ ...chosen, runner: e.target.value }); setStaged(null); setWarning(null) }} data-testid="wsp-library-runner">
                {runners.map((r) => <option key={r.id} value={r.id}>{r.name}{r.reachable ? '' : ' (not answering)'}</option>)}
              </select>
            </label>
            <label className="row" style={{ gap: 4 }}>channel <input className="input mono" style={{ width: 90 }} value={channel} onChange={(e) => { setChosen({ ...chosen, channel: e.target.value.trim() }); setStaged(null); setWarning(null) }} data-testid="wsp-library-channel" /></label>
          </>
        )}
        {phase && <span className="hint" data-testid="wsp-library-phase">{PHASE_WORDS[phase]}</span>}
      </div>
      {where && <div className="hint" data-testid="wsp-library-where">{where}</div>}
      {where === null && isProduction(releaseChannels, channel) && (
        <div className="banner" role="alert" data-testid="wsp-library-production"><span className="mark">!</span><span>This stages the draft in a production channel ({channel} on {runners.find((r) => r.id === runner)?.name ?? runner}): it replaces the version staged there, not the one production serves. The validation creates a scratch table on the connection and drops it again.</span></div>
      )}
      {where === null && <ReadsProduction deploy={staged ?? previous.data?.deploy} task={LIBRARY_VALIDATE_TASK} testid="wsp-library-reads-production" />}
      {warning && <RunnerWarning text={warning} testid="wsp-library-warning" />}
      {validate.data && <LibraryValidationView run={validate.data} />}
      {canWrite && (
        <form className="row" style={{ gap: 6, marginTop: 8, flexWrap: 'wrap', alignItems: 'center' }} data-testid="wsp-new-library"
          onSubmit={(e) => { e.preventDefault(); if (typeof library !== 'string' && !write.isPending) write.mutate(async () => { await answered(workspaceApi.installSyncLibrary(project, id, library)); setPackages(''); setVersion(''); setAs('') }) }}>
          <input className="input mono" style={{ flex: 2, minWidth: 160 }} aria-label="Packages" placeholder="Microsoft.Data.SqlClient or mysql-connector" value={packages} onChange={(e) => setPackages(e.target.value)} data-testid="wsp-new-library-packages" />
          <input className="input mono" style={{ width: 100 }} aria-label="Version" placeholder="5.2.2" value={version} onChange={(e) => setVersion(e.target.value)} data-testid="wsp-new-library-version" />
          <input className="input mono" style={{ width: 140 }} aria-label="Library id" placeholder="id (optional)" value={as} onChange={(e) => setAs(e.target.value)} data-testid="wsp-new-library-as" />
          <button type="submit" className="btn" disabled={typeof library === 'string' || write.isPending} data-testid="wsp-new-library-go">Install library</button>
          {typeof library === 'string' && packages !== '' && <span className="hint" data-testid="wsp-new-library-why">{library}</span>}
        </form>
      )}

      <h4 style={{ margin: '12px 0 4px' }}>Drivers</h4>
      {drivers.data?.drivers.length === 0 && <div className="hint" data-testid="wsp-drivers-none">No driver of the draft's own: the built-in drivers need none.</div>}
      {drivers.data?.drivers.map((d) => (
        <div key={d.id} className="grid-row" style={{ gap: 8, flexWrap: 'wrap' }} data-testid="wsp-driver" data-id={d.id}>
          <span className="mono">{d.id}</span>
          <span className="hint">{d.kind}{d.display_name ? `, ${d.display_name}` : ''}{d.library ? `, library ${d.library}` : ''}</span>
          {d.problem && <span className="error" data-testid="wsp-driver-problem">{d.problem}</span>}
          {canWrite && <button type="button" className="btn" disabled={write.isPending} data-testid="wsp-driver-remove" onClick={() => write.mutate(() => answered(workspaceApi.uninstallSyncDriver(project, id, d.id)))}>Remove</button>}
        </div>
      ))}
      {canWrite && (
        <form className="row" style={{ gap: 6, marginTop: 8, flexWrap: 'wrap', alignItems: 'center' }} data-testid="wsp-new-driver"
          onSubmit={(e) => { e.preventDefault(); if (typeof driverBody !== 'string' && !write.isPending) write.mutate(async () => { await answered(workspaceApi.installSyncDriver(project, id, driverBody)); setDriver({ id: '', version: '', template: '', library: '', package: '', driverType: '' }) }) }}>
          <input className="input mono" style={{ width: 120 }} aria-label="Driver id" placeholder="legacy" value={driver.id} onChange={(e) => setDriver({ ...driver, id: e.target.value })} data-testid="wsp-new-driver-id" />
          <select className="input" aria-label="Template" value={driver.template} onChange={(e) => setDriver({ ...driver, template: e.target.value })} data-testid="wsp-new-driver-template">
            <option value="">minimal descriptor</option>
            {drivers.data?.templates.map((t) => <option key={t.id} value={t.id} title={t.description}>{t.display_name}</option>)}
          </select>
          <input className="input mono" style={{ width: 140 }} aria-label="Driver library" placeholder="library (optional)" value={driver.library} onChange={(e) => setDriver({ ...driver, library: e.target.value })} data-testid="wsp-new-driver-library" />
          <input className="input mono" style={{ width: 160 }} aria-label="Compiled driver package" placeholder="compiled: package" value={driver.package} onChange={(e) => setDriver({ ...driver, package: e.target.value })} data-testid="wsp-new-driver-package" />
          <input className="input mono" style={{ width: 160 }} aria-label="Compiled driver type" placeholder="compiled: driver type" value={driver.driverType} onChange={(e) => setDriver({ ...driver, driverType: e.target.value })} data-testid="wsp-new-driver-type" />
          <input className="input mono" style={{ width: 90 }} aria-label="Driver version" placeholder="1.0.0" value={driver.version} onChange={(e) => setDriver({ ...driver, version: e.target.value })} data-testid="wsp-new-driver-version" />
          <button type="submit" className="btn" disabled={typeof driverBody === 'string' || write.isPending} data-testid="wsp-new-driver-go">Install driver</button>
          {typeof driverBody === 'string' && driver.id !== '' && <span className="hint" data-testid="wsp-new-driver-why">{driverBody}</span>}
        </form>
      )}
      <ErrorBanner error={write.error ?? validate.error ?? libraries.error ?? drivers.error ?? null} />
    </div>
  )
}
