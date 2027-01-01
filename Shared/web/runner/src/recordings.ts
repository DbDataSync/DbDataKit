import { formatBytes, request } from '@dbdatakit/shell'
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

/** The project of the draft the version came from: a recording's path is inside the project's folder, where its tests read it. */
const projectPath = (origin: WorkspaceOrigin) =>
  `/relay/${encodeURIComponent(origin.instance)}/api/v1/workspaces/${encodeURIComponent(origin.workspace)}/drafts/${encodeURIComponent(origin.draft)}/projects/${encodeURIComponent(origin.project)}`

/** The size a file of the draft may be, as the Workspace answers it with the project's file list (`max_file_bytes`), read through the console's relay. */
export const draftFileLimit = async (origin: WorkspaceOrigin): Promise<number> =>
  (await request<{ max_file_bytes: number }>(`${projectPath(origin)}/files`)).max_file_bytes

/** The Workspace's call that adds a recording to a draft's tests, through the console's relay as the signed-in person (`recording add`); the Workspace checks the file and that the draft is theirs. */
export const addRecordingToDraft = (origin: WorkspaceOrigin, path: string, content: string) =>
  request<{ path: string; created: boolean; size: number }>(
    `${projectPath(origin)}/recordings`,
    { method: 'POST', body: JSON.stringify({ path: path.trim(), content }) },
  )
