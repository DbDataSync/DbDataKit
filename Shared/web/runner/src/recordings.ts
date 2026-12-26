import { formatBytes, isProduction, PRODUCTION, request } from '@dbdatakit/shell'
import type { WorkspaceOrigin } from './origin'

/** One slot a recorded run kept (`GET /api/v1/runs/{id}/http-recordings`): how many exchanges, how large, and why recording stopped early, if it did. */
export interface RunRecording {
  slot: string
  connection: string
  entries: number
  size: number
  stopped: string | null
  recorded: string
}

/** The warning shown before a recorded run in production starts: what its recording holds and where it can go. Null in any other channel; the run goes ahead either way. */
export const recordingWarning = (channel: string): string | null =>
  isProduction(channel)
    ? `A recorded run in ${PRODUCTION} keeps the answers production's APIs give, which may be customer data. The recording stays on this Runner, where its operators read it, until the Runner group's retention removes it (30 days unless state.retention in the Runner's server.yaml says otherwise); a person who reviews it can add it to a draft's tests, where every viewer of the project reads it and git keeps it once it is committed.`
    : null

/** Where in a draft a slot's recording goes unless the person names another place: beside the tests that read it. */
export const recordingPath = (slot: string): string => `tests/recordings/${slot.replace(/[^A-Za-z0-9_.-]/g, '-')}.json`

/** A path the Workspace takes for a recording: under `tests/`, with no `..`. */
export function recordingPathProblem(path: string): string | null {
  const p = path.trim()
  if (!p.startsWith('tests/') || p.length <= 'tests/'.length) return 'A recording goes under tests/, where the tests read it.'
  if (p.split('/').some((part) => part === '..' || part === '')) return 'Write the path with no empty part and no "..".'
  return null
}

/** One recording in words: `3 requests, 2.1 KB`, and why it stopped when it did. */
export function recordingText(r: RunRecording): string {
  return `${r.entries} ${r.entries === 1 ? 'request' : 'requests'}, ${formatBytes(r.size)}${r.stopped ? `; recording stopped early: ${r.stopped}` : ''}`
}

/** Why a recording cannot be added to a draft: a file of a draft is at most `maxBytes` (the Workspace's limit), and a larger one is offered for Download only. Null when it fits, or the limit is not known yet. */
export const recordingTooLarge = (r: RunRecording, maxBytes: number | null): string | null =>
  maxBytes !== null && r.size > maxBytes ? `Over the ${formatBytes(maxBytes)} a file of a draft may be: download it and keep a smaller part.` : null

const draftPath = (origin: WorkspaceOrigin) =>
  `/relay/${encodeURIComponent(origin.instance)}/api/v1/projects/${encodeURIComponent(origin.project)}/workspaces/${encodeURIComponent(origin.workspace)}`

/** The size a file of the draft may be, as the Workspace answers it with the draft's file list (`max_file_bytes`), read through the console's relay. */
export const draftFileLimit = async (origin: WorkspaceOrigin): Promise<number> =>
  (await request<{ max_file_bytes: number }>(`${draftPath(origin)}/files`)).max_file_bytes

/** The Workspace's call that adds a recording to a draft's tests, through the console's relay as the signed-in person (`recording add`); the Workspace checks the file and that the draft is theirs. */
export const addRecordingToDraft = (origin: WorkspaceOrigin, path: string, content: string) =>
  request<{ path: string; created: boolean; size: number }>(
    `${draftPath(origin)}/recordings`,
    { method: 'POST', body: JSON.stringify({ path: path.trim(), content }) },
  )
