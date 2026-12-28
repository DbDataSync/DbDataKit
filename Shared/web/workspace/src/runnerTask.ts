// One of a Sync set's tasks run on a Runner for a screen (the validation of a library against a connection): the Workspace server builds the draft, the console stages the build in the
// channel the person picks as the signed-in person (production as any other, with a warning), and runs the task there; the answer comes back through the console and is kept nowhere.
// The Workspace server runs no task: it only builds.
import { channelNameProblem, DEV } from '@dbdatakit/shell'
import type { BuildDetail, BuildSummary } from './api'
import type { RunAnswer } from './authoringReads'
import type { DeployAnswer, DeployBody, RunnerVersion } from './deploys'
import { BUILD_STATUS, buildBusy } from './model'

/** The channel a task stages in when the draft was never deployed to a Runner. */
export const DEFAULT_TASK_CHANNEL = DEV

/** Where a task runs: the Workspace server (the console's id), the draft, and the Runner (the console's id) and channel it is staged in. */
export interface RunnerTaskPlace { workspaceServer: string; project: string; workspace: string; runner: string; channel: string }

/** What a task's run is doing now, for the words beside the button. */
export type RunnerTaskPhase = 'building' | 'staging' | 'running'

/** The calls a run of one of the set's tasks on a Runner makes, so a test of this module can stand in for the servers; `T` is what the task answers. */
export interface RunnerTaskCalls<T> {
  requestBuild: (project: string, id: string) => Promise<BuildSummary>
  build: (project: string, id: string, build: string) => Promise<BuildDetail>
  deploy: (body: DeployBody) => Promise<DeployAnswer>
  answer: (deploy: string, task: string, inputs: Record<string, string>) => Promise<RunAnswer<T>>
  followAnswer: (deploy: string, run: string) => Promise<RunAnswer<T>>
  wait: (ms: number) => Promise<void>
}

/** A run of one of the set's tasks that ended: its answer, the run on the Runner (its link and the Runner's name), the build and the version it staged. */
export interface RunnerTaskRun<T> { answer: T; run_id: string; link: string; runner_name: string; channel: string; build: string; version: number | null }

/** What a screen is told while the run is made: the console's deploy once the build is staged, before the task starts, and what the Runner warned of when it queued the run. */
export interface RunnerTaskEvents { onStaged?: (deploy: string) => void; onQueued?: (warning: string | null) => void }

/** How often a build and a run are asked again, and for how long at most. */
const POLL_MS = 1200
const BUILD_LIMIT_MS = 10 * 60_000
const RUN_LIMIT_MS = 6 * 60_000

/**
 * The Runner and channel a task is staged in, unless the person chose: the Runner and channel of the draft's newest deploy to a Runner, whatever the channel, and otherwise the first
 * Runner the console has, in `dev`. Null when the console has no Runner.
 */
export function defaultRunnerTaskPlace(newest: RunnerVersion | null, runners: readonly { id: string }[]): { runner: string; channel: string } | null {
  if (newest) return { runner: newest.target, channel: newest.channel }
  return runners[0] ? { runner: runners[0].id, channel: DEFAULT_TASK_CHANNEL } : null
}

/** Why a channel cannot take a task, or null when it can. */
export function channelProblem(channel: string): string | null {
  return channelNameProblem(channel)
}

/**
 * Runs the set's task `task` with `inputs` on the saved draft: builds the draft, waits for the build, stages it in `place.channel` of `place.runner` through the console (with `note` on the version), runs the task there and
 * waits for its answer. `what` names the run in the words of a failure ("The validation") and `notRun` says what did not happen when the draft does not build ("the library was not validated"). Throws with the reason when the build fails, the console or the Runner refuses, or the run fails.
 */
export async function runTaskOnRunner<T>(calls: RunnerTaskCalls<T>, place: RunnerTaskPlace, task: string, inputs: Record<string, string>, note: string, what: string, notRun: string, onPhase: (phase: RunnerTaskPhase) => void, events: RunnerTaskEvents = {}): Promise<RunnerTaskRun<T>> {
  const refused = channelProblem(place.channel)
  if (refused) throw new Error(refused)

  onPhase('building')
  let build = await calls.requestBuild(place.project, place.workspace)
  for (let waited = 0; buildBusy(build.status); waited += POLL_MS) {
    if (waited > BUILD_LIMIT_MS) throw new Error(`Build ${build.id} has not ended after ${BUILD_LIMIT_MS / 60_000} minutes; see the Builds tab.`)
    await calls.wait(POLL_MS)
    build = (await calls.build(place.project, place.workspace, build.id)).build
  }
  if (build.status !== BUILD_STATUS.succeeded) throw new Error(`The draft did not build, so ${notRun}: ${build.message ?? build.status}`)

  onPhase('staging')
  const staged = await calls.deploy({ workspaceServer: place.workspaceServer, project: place.project, workspace: place.workspace, build: build.id, target: place.runner, channel: place.channel, serve: false, note })

  onPhase('running')
  const deploy = staged.deploy.id
  events.onStaged?.(deploy)
  let run = await calls.answer(deploy, task, inputs)
  events.onQueued?.(run.warning ?? null)
  for (let waited = 0; run.state === 'running'; waited += POLL_MS) {
    if (waited > RUN_LIMIT_MS) throw new Error(`${what} is still running on ${run.runner_name}; its run is ${run.link}.`)
    await calls.wait(POLL_MS)
    run = await calls.followAnswer(deploy, run.run_id)
  }
  if (run.state !== 'done' || !run.answer) throw new Error(run.error ?? `${what}'s run on ${run.runner_name} ended without an answer.`)
  return { answer: run.answer, run_id: run.run_id, link: run.link, runner_name: run.runner_name, channel: run.channel, build: build.id, version: staged.deploy.version }
}
