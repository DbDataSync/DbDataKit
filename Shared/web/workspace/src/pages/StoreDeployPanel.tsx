import { useState } from 'react'
import { Link as ConsoleLink } from 'react-router-dom'
import { useMutation, useQuery } from '@tanstack/react-query'
import { ErrorBanner, parseYaml, PRODUCTION, SUCCEEDED } from '@dbdatakit/shell'
import { workspaceApi, type BuildSummary, type StagedRun, type StagedRunStarted } from '../api'
import { deployApi, deployBody, deployPlace, deployTargets, useDeployOn, useHostedServer } from '../deploys'
import { BUILD_STATUS, buildBusy } from '../model'
import { followStagedRun } from './SyncProvisioningPanel'
import { ReadsProduction, RunnerWarning } from './ProductionReadWarning'

/** The step the task `deploy` records its report as (`DbDataKit.DataModel.Runner`, `ModelDeploySteps.Report`). */
export const DeployStep = 'deploy-report'

/** What loading one seed did, or would do, to its entity's table (`ModelSeedChange`): the seed's rows and the rows inserted, updated and deleted. */
export interface SeedChange { table: string; file: string; rows: number; inserted: number; updated: number; deleted: number }

/** What a run of `deploy` reports (the step `deploy-report`): what it did or would do to the model's schema, and to the rows of its seeds' tables (none when the package carries no seed). */
/** `statementText` is the exact text of the statements, which the person approves and the run that applies them checks. */
export interface DeployReport { model: string; schema: string; engine: string; action: 'create' | 'expand' | 'none' | string; dryRun: boolean; applied: boolean; statements: string[]; blocked: string[]; notes: string[]; seeds?: SeedChange[] | null; statementText?: string }

/** The step the task `contract` records its report as (`ModelContractSteps.Report`). */
export const ContractStep = 'contract-report'

/** What a run of `contract` reports: the plan's hash (what an approval names), its steps, what blocks it, the notes and the columns it drops as the lineage graph names them. */
export interface ContractReport {
  model: string; schema: string; engine: string; hash: string; dryRun: boolean; applied: boolean
  steps: { object: string; description: string; text: string; requiresEveryRowToHaveAValue: boolean }[]
  blocked: string[]; notes: string[]; dropped: { description: string; columnId: string; datasetId: string }[]
  /** The exact text of the steps' statements, which the person approves with the hash and the run checks. */
  statementText?: string
}

/** The newest report of a run, of whatever task (null when it recorded none). */
function reportOf<T>(run: StagedRun): T | null {
  const step = [...(run.steps ?? [])].reverse().find((s) => s.result && typeof s.result === 'object')
  return (step?.result as T | undefined) ?? null
}

/** Whether a contract plan may be approved: it has steps and nothing blocks it. */
export const canContract = (r: ContractReport | null): boolean => !!r && r.dryRun && r.steps.length > 0 && r.blocked.length === 0

/** The allowances a person typed (comma or space separated): a node id, `<name>@<channel>`, a name, or `server:<name>`. */
export const allowancesOf = (text: string): string[] => text.split(/[\s,]+/).map((a) => a.trim()).filter(Boolean)

/** The models of a draft: the names of `models/<name>.yaml`, in order. */
export const modelsOf = (paths: readonly string[]): string[] =>
  paths.map((p) => /^models\/([^/]+)\.ya?ml$/.exec(p)?.[1]).filter((n): n is string => !!n).sort()

/** The package a model's deploy runs as on a Runner (`ModelPackage.NameOf`): `model-<name>`, lower case, what a package name does not take made a dash, at most 64. */
export const packageOf = (model: string): string =>
  ('model-' + [...model.toLowerCase()].map((c) => (/[a-z0-9_-]/.test(c) ? c : '-')).join('')).slice(0, 64)

/** The connection a model's text names in `storage.connection`: what the Runner's slot `storage` is bound to unless the person names another. */
export function storageConnectionOf(text: string): string {
  const parsed = parseYaml(text)
  const storage = (parsed.value as { storage?: { connection?: unknown } } | null)?.storage
  return typeof storage?.connection === 'string' ? storage.connection : ''
}

/** The report a run recorded (its newest `deploy-report` step), or null when it recorded none (a run that failed before it planned). */
export const deployReportOf = (run: StagedRun): DeployReport | null => reportOf<DeployReport>(run)

/** The contract report a run recorded, or null. */
export const contractReportOf = (run: StagedRun): ContractReport | null => reportOf<ContractReport>(run)

/** Whether a seed's load changes any row of its table. */
export const seedChanges = (c: SeedChange): boolean => c.inserted + c.updated + c.deleted > 0

/** Whether a dry run's report allows the deploy itself: it planned a change to the tables or to a seed's rows, and nothing is blocked (a blocked change is the contract step's, not a deploy's). */
export const canApply = (report: DeployReport | null): boolean =>
  !!report && report.dryRun && report.blocked.length === 0 && (report.statements.length > 0 || (report.seeds ?? []).some(seedChanges))

/** A seed's line: what its load does, or would do, to its table. */
export function seedLine(c: SeedChange, dryRun: boolean): string {
  if (!seedChanges(c)) return `${c.table}: ${c.rows} row(s) from ${c.file}, already in the table.`
  const counts = `${c.inserted} inserted, ${c.updated} updated, ${c.deleted} deleted`
  return `${c.table}: ${c.rows} row(s) from ${c.file}, ${dryRun ? `would be ${counts}` : counts}.`
}

/** What a report says in a sentence. */
export function reportLine(r: DeployReport): string {
  const where = `${r.schema} (${r.engine})`
  if (r.action === 'none') return (r.seeds ?? []).some(seedChanges)
    ? `The tables of ${r.model} in ${where} are what the model says; ${r.dryRun ? 'a deploy would change the rows of its seeds' : 'the deploy loaded its seeds'}.`
    : `The tables of ${r.model} in ${where} are what the model says: nothing to do.`
  const [verb, done] = r.action === 'create' ? ['create', 'created'] : ['expand', 'expanded']
  if (r.dryRun) return `A deploy would ${verb} the tables of ${r.model} in ${where}: ${r.statements.length} statement(s)${r.blocked.length > 0 ? `, ${r.blocked.length} blocked` : ''}.`
  return r.applied ? `Deployed: ${done} the tables of ${r.model} in ${where}.` : `Not deployed: the tables of ${r.model} in ${where} were left as they were.`
}

/** Waits for a build to end (each `intervalMs`, at most `attempts` times) and returns it; the last read when it has not ended. */
export async function followBuild(read: () => Promise<BuildSummary>, intervalMs = 1000, attempts = 600): Promise<BuildSummary> {
  let b = await read()
  for (let i = 1; i < attempts && buildBusy(b.status); i++) {
    await new Promise((r) => setTimeout(r, intervalMs))
    b = await read()
  }
  return b
}

/** A run of the model's package: what started it, the run read back, and the console's deploy that staged the version it runs. */
interface Deployed { started: StagedRunStarted; run: StagedRun; deploy: string }

/** A run's line: its id, package, version, channel and outcome, a link to it on the Runner's screens, and its failure. */
function RunHead({ result }: { result: Deployed }) {
  const { run, started } = result
  return (
    <>
      <div>
        Run <span className="mono">{run.id}</span> of {started.task} of {started.package} version {run.version ?? started.version} on {started.channel}:{' '}
        <span className={run.outcome === SUCCEEDED ? '' : 'error'}>{run.finished ? run.outcome : `${run.outcome}, not ended yet`}</span>
        {started.instance && <> (<ConsoleLink to={`/servers/${encodeURIComponent(started.instance)}/runs?run=${encodeURIComponent(run.id)}`} data-testid="wsp-deploy-run-link">the run on {started.target}</ConsoleLink>)</>}
      </div>
      {run.failure && <div className="error" data-testid="wsp-deploy-failure">{run.failure.message}</div>}
    </>
  )
}

export function DeployResult({ result }: { result: Deployed }) {
  const { run } = result
  const report = deployReportOf(run)
  return (
    <div className="card flush" style={{ marginTop: 8, padding: '6px 10px' }} data-testid="wsp-deploy-result" data-outcome={run.outcome} data-dry={report ? String(report.dryRun) : undefined}>
      <RunHead result={result} />
      {report && (
        <>
          <div data-testid="wsp-deploy-line">{reportLine(report)}</div>
          {report.statements.map((s, i) => <div key={i} className="mono hint" data-testid="wsp-deploy-statement">{s}</div>)}
          {report.dryRun && report.statementText && (
            <details data-testid="wsp-deploy-sql">
              <summary className="hint">The exact statements Deploy approves and runs</summary>
              <pre className="mono">{report.statementText}</pre>
            </details>
          )}
          {report.blocked.map((s, i) => <div key={i} className="error" data-testid="wsp-deploy-blocked">Blocked: {s}</div>)}
          {report.notes.map((s, i) => <div key={i} className="hint" data-testid="wsp-deploy-note">{s}</div>)}
          {(report.seeds ?? []).length > 0 && (
            <table className="table" data-testid="wsp-deploy-seeds">
              <thead><tr><th>Seed</th><th>Rows</th><th>Inserted</th><th>Updated</th><th>Deleted</th></tr></thead>
              <tbody>
                {report.seeds!.map((c) => (
                  <tr key={c.table} data-testid="wsp-deploy-seed" data-table={c.table} data-inserted={c.inserted} data-updated={c.updated} data-deleted={c.deleted} title={seedLine(c, report.dryRun)}>
                    <td className="mono">{c.table} <span className="hint">({c.file})</span></td>
                    <td>{c.rows}</td><td>{c.inserted}</td><td>{c.updated}</td><td className={c.deleted > 0 ? 'error' : ''}>{c.deleted}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </>
      )}
    </div>
  )
}

/** A contract run: the plan (each step in words and as the statement), what blocks it, the notes, the columns it drops and its hash; or, after an approval, whether it ran. */
export function ContractResult({ result }: { result: Deployed }) {
  const report = contractReportOf(result.run)
  return (
    <div className="card flush" style={{ marginTop: 8, padding: '6px 10px' }} data-testid="wsp-contract-result" data-outcome={result.run.outcome} data-dry={report ? String(report.dryRun) : undefined}>
      <RunHead result={result} />
      {report && (
        <>
          <div data-testid="wsp-contract-line">
            {report.dryRun
              ? report.steps.length === 0 && report.blocked.length === 0 ? `The tables of ${report.model} in ${report.schema} have nothing to contract.` : `The contract of ${report.model} in ${report.schema} (${report.engine}) would run ${report.steps.length} step(s). Plan ${report.hash.slice(0, 12)}.`
              : report.applied ? `Contracted: ${report.steps.length} step(s) ran on ${report.schema}.` : `Not contracted: ${report.schema} was left as it was.`}
          </div>
          {report.steps.map((s, i) => (
            <div key={i} data-testid="wsp-contract-step">
              <div className="hint">{s.description}{s.requiresEveryRowToHaveAValue ? ' (every row must have a value first)' : ''}</div>
              <pre className="mono" style={{ margin: 0, overflow: 'auto', maxHeight: 160 }}>{s.text}</pre>
            </div>
          ))}
          {report.blocked.map((s, i) => <div key={i} className="error" data-testid="wsp-contract-blocked">Blocked: {s}</div>)}
          {report.notes.map((s, i) => <div key={i} className="hint" data-testid="wsp-contract-note">{s}</div>)}
          {report.dryRun && report.dropped.length > 0 && <div className="hint" data-testid="wsp-contract-dropped">Before it runs, the Gateways the console manages are asked who reads: {report.dropped.map((d) => d.description).join('; ')}.</div>}
        </>
      )}
    </div>
  )
}

/**
 * The Deploy tab of a Store project's workspace (plan 33 SC24): a model's tables created or expanded by a Runner. **Dry run** builds the draft, stages the model's deploy package on a channel of a Runner with the slot `storage` bound
 * to a connection the Runner holds, and runs the manual task `deploy` of that staged version for the signed-in person without writing; **Deploy** runs it again on the same version, writing. The login is the Runner's; this server holds none.
 * The stage is the console's deploy of the build and the runs go through the console as the person (Design: docs/publishing.md#runs-of-a-deployed-build): the Workspace server only builds.
 */
export function StoreDeployPanel({ project, id, paths, seedsOnly = false }: { project: string; id: string; paths: readonly string[]; seedsOnly?: boolean }) {
  const models = modelsOf(paths)
  const [chosen, setChosen] = useState('')
  const model = chosen !== '' && models.includes(chosen) ? chosen : (models[0] ?? '')
  const [target, setTarget] = useState('')
  const [channel, setChannel] = useState(PRODUCTION)
  const [connection, setConnection] = useState<string | null>(null)
  const [schema, setSchema] = useState('')
  const server = useHostedServer()
  const servers = useQuery({ queryKey: ['console', 'servers'], queryFn: deployApi.servers, enabled: server !== null, staleTime: 10_000 })
  const runners = deployTargets(servers.data ?? [], undefined).filter((t) => t.product === 'runner')
  const runner = target !== '' && runners.some((t) => t.id === target) ? target : (runners[0]?.id ?? '')
  const file = paths.find((p) => p === `models/${model}.yaml` || p === `models/${model}.yml`)
  const text = useQuery({ queryKey: ['workspace', project, id, 'file', file], queryFn: () => workspaceApi.readFile(project, id, file!), enabled: !!file })
  const storage = connection ?? storageConnectionOf(text.data ?? '')

  // the deploy the runs are of: what this screen staged, or else the newest one of the model's package on the channel, so the warning can be read before anything is staged
  const [stagedDeploy, setStagedDeploy] = useState<string | null>(null)
  const previous = useDeployOn(project, id, runner, channel.trim(), model ? packageOf(model) : null)
  const asked = stagedDeploy ?? previous.data?.deploy ?? null
  // what the Runner warned of when it queued the newest run started here
  const [warning, setWarning] = useState<string | null>(null)
  const forgetStaged = () => { setStagedDeploy(null); setWarning(null) }

  // the dry run is the Runner's and needs no approval; the deploy itself carries the statements the person read in the dry run's report, which the console signs and the task checks
  const run = async (deploy: string, dry: boolean, statements = ''): Promise<Deployed> => {
    const inputs: Record<string, string> = schema.trim() ? { schema: schema.trim() } : {}
    setWarning(null)
    const started = (await deployApi.run(deploy, 'deploy', inputs, false, dry ? { dryRun: true } : { statements })).run
    setWarning(started.warning ?? null)
    return { started, deploy, run: await followStagedRun(() => deployApi.runOf(deploy, started.run_id, DeployStep)) }
  }
  // builds the draft as it is and has the console stage the model's package on the Runner's channel, its slot storage bound; the console's deploy is what the tasks run of
  const stage = async (): Promise<string> => {
    if (!server) throw new Error('A model is deployed through the console that manages this Workspace server; open this draft from the console.')
    if (!runner) throw new Error('The console manages no Runner. An administrator adds one under Servers; then a model can be deployed through it.')
    if (!storage.trim()) throw new Error('Name the connection on the Runner the model\'s tables are in (the slot storage is bound to it).')
    const requested = await workspaceApi.requestBuild(project, id)
    const built = await followBuild(async () => (await workspaceApi.build(project, id, requested.id)).build)
    if (built.status !== BUILD_STATUS.succeeded) throw new Error(`The build ${built.status === BUILD_STATUS.failed ? 'failed' : 'did not end'}${built.message ? `: ${built.message}` : ''}. See the Builds tab.`)
    const deployed = await deployApi.deploy(deployBody({ ...deployPlace(server, project, id), build: built.id }, runner, '', { channel: channel.trim(), model, bind: { storage: storage.trim() } }))
    setStagedDeploy(deployed.deploy.id)
    return deployed.deploy.id
  }
  const dry = useMutation({ mutationFn: async (): Promise<Deployed> => run(await stage(), true) })
  const report = dry.data ? deployReportOf(dry.data.run) : null
  const apply = useMutation({ mutationFn: () => run(dry.data!.deploy, false, report?.statementText ?? '') })

  const [allow, setAllow] = useState('')
  const plan = useMutation({
    mutationFn: async (): Promise<Deployed> => {
      const deploy = dry.data?.deploy ?? await stage()
      setWarning(null)
      const started = (await deployApi.run(deploy, 'contract', schema.trim() ? { schema: schema.trim() } : {}, false, { dryRun: true })).run
      setWarning(started.warning ?? null)
      return { started, deploy, run: await followStagedRun(() => deployApi.runOf(deploy, started.run_id, ContractStep)) }
    },
  })
  const planned = plan.data ? contractReportOf(plan.data.run) : null
  const contract = useMutation({
    mutationFn: async (): Promise<Deployed> => {
      const { deploy, run: read } = plan.data!
      setWarning(null)
      const started = (await deployApi.contract(deploy, { planRun: read.id, approve: planned!.hash, statements: planned!.statementText ?? '', allowConsumer: allowancesOf(allow) })).run
      setWarning(started.warning ?? null)
      return { started, deploy, run: await followStagedRun(() => deployApi.runOf(deploy, started.run_id, ContractStep)) }
    },
  })
  const busy = dry.isPending || apply.isPending || plan.isPending || contract.isPending

  if (models.length === 0) return <div className="hint" data-testid="wsp-deploy-no-model">No model yet: a model's tables are deployed once the draft has one.</div>
  return (
    <div data-testid="wsp-deploy">
      <div className="hint" style={{ marginBottom: 6 }}>
        {seedsOnly
          ? 'What a deploy of a model would load from its seeds on a Runner: the draft is built and the model\'s package staged on the channel (not served), then its task deploy runs for you as a dry run with the Runner\'s login, and each seed\'s inserts, updates and deletes are counted against the table there. Deploy creates or expands the tables and loads the seeds.'
          : 'Creates the tables of a model, or adds what the model has gained, on a Runner: the draft is built and the model\'s package staged there (not served), then its task deploy runs for you with the Runner\'s login. A dry run comes first and writes nothing; removing a column or a table is never done here.'}
      </div>
      <div className="row" style={{ gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>
        <select className="input mono" aria-label="Model" value={model} onChange={(e) => { setChosen(e.target.value); setConnection(null); forgetStaged(); dry.reset(); apply.reset(); plan.reset(); contract.reset() }} data-testid="wsp-deploy-model">
          {models.map((m) => <option key={m} value={m}>{m}</option>)}
        </select>
        <select className="input" aria-label="Runner" value={runner} onChange={(e) => { setTarget(e.target.value); forgetStaged() }} data-testid="wsp-deploy-runner" disabled={runners.length === 0}>
          {runners.length === 0 ? <option value="">No Runner</option> : runners.map((t) => <option key={t.id} value={t.id}>{t.name}</option>)}
        </select>
        <input className="input mono" style={{ width: 110 }} aria-label="Channel" value={channel} onChange={(e) => { setChannel(e.target.value); forgetStaged() }} data-testid="wsp-deploy-channel" />
        <input className="input mono" style={{ width: 150 }} aria-label="Connection on the Runner" placeholder="connection" value={storage} onChange={(e) => setConnection(e.target.value)} data-testid="wsp-deploy-connection" />
        <input className="input mono" style={{ width: 150 }} aria-label="Schema" placeholder={`schema (${model})`} value={schema} onChange={(e) => setSchema(e.target.value)} data-testid="wsp-deploy-schema" />
        <button type="button" className="btn btn-primary" disabled={busy || !runner || channel.trim() === ''} data-testid="wsp-deploy-dry" onClick={() => { apply.reset(); dry.mutate() }}>{dry.isPending ? 'Building and planning...' : 'Dry run'}</button>
        <button type="button" className="btn" disabled={busy || !canApply(report)} data-testid="wsp-deploy-apply" onClick={() => apply.mutate()}>{apply.isPending ? 'Deploying...' : 'Deploy'}</button>
      </div>
      <ReadsProduction deploy={asked} task="deploy" testid="wsp-deploy-reads-production" />
      {warning && <RunnerWarning text={warning} testid="wsp-deploy-warning" />}
      {servers.isSuccess && runners.length === 0 && <div className="hint" data-testid="wsp-deploy-no-runner">The console manages no Runner: an administrator adds one under Servers.</div>}
      <ErrorBanner error={dry.error ?? apply.error} />
      {dry.data && <DeployResult result={dry.data} />}
      {apply.data && <DeployResult result={apply.data} />}

      {!seedsOnly && <div style={{ marginTop: 18 }} data-testid="wsp-contract">
        <div className="hint" style={{ marginBottom: 6 }}>The contract step removes what the model no longer has (a column is dropped) and makes required what it now requires. Read the plan first; what runs is exactly the plan you approve, and only once no other node (a Build model, a replication, a semantic model, an app, a page) reads what it drops, or you confirm each, which is recorded.</div>
        <div className="row" style={{ gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>
          <button type="button" className="btn" disabled={busy || !runner || channel.trim() === ''} data-testid="wsp-contract-plan" onClick={() => { contract.reset(); plan.mutate() }}>{plan.isPending ? 'Reading the plan...' : 'Plan the contract'}</button>
          {canContract(planned) && (
            <>
              <input className="input mono" style={{ minWidth: 220, flex: 1 }} aria-label="Confirm" placeholder="confirm: node id, name@channel, server:name" value={allow} onChange={(e) => setAllow(e.target.value)} data-testid="wsp-contract-allow" />
              <button type="button" className="btn btn-primary" disabled={busy} data-testid="wsp-contract-apply" onClick={() => contract.mutate()}>{contract.isPending ? 'Contracting...' : `Contract (plan ${planned!.hash.slice(0, 12)})`}</button>
            </>
          )}
        </div>
        <ReadsProduction deploy={asked} task="contract" testid="wsp-contract-reads-production" />
        <ErrorBanner error={plan.error ?? contract.error} />
        {plan.data && <ContractResult result={plan.data} />}
        {contract.data && <ContractResult result={contract.data} />}
      </div>}
    </div>
  )
}
