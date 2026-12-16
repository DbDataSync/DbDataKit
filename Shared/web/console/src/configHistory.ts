import { request } from '@dbdatakit/shell'

/** One commit of the console's configuration files: who made it and what it says. `authorId` is `console` for the console's own changes. */
export interface ConfigCommit { sha: string; message: string; author: string; authorId: string; at: string }

/** One file of a commit, with its text before and after (null for an added or a deleted file, or a file too large to show). */
export interface ConfigFileChange { path: string; kind: 'added' | 'modified' | 'deleted' | 'renamed' | string; before: string | null; after: string | null }

export interface ConfigCommitDiff { sha: string; message: string; changes: ConfigFileChange[]; truncated: boolean }

/** A kept file changed on the machine that no commit has taken. */
export interface UncommittedFile { path: string; kind: 'added' | 'modified' | 'deleted' | string }

/**
 * Where one server stands with its part of the configuration (`servers/<server>/` in the console's repository): `expected` is the newest commit
 * of its part, `held` the commit its local copy was made from. A server with `keepsCopy` false (a Workspace) keeps no copy.
 */
export interface ServerConfigCopy {
  server: string; name: string; folder: string; expected: string | null; held: string | null; receivedAt: string | null
  keepsCopy: boolean; reachable: boolean; behind: boolean; checkedAt: string | null; taken: number; problem: string | null
}

export const configHistoryApi = {
  history: (path?: string) => request<ConfigCommit[]>(`/api/config/history${path ? `?path=${encodeURIComponent(path)}` : ''}`),
  commit: (sha: string) => request<ConfigCommitDiff>(`/api/config/commits/${encodeURIComponent(sha)}`),
  uncommitted: () => request<UncommittedFile[]>('/api/config/uncommitted'),
  commitUncommitted: (note?: string) => request<{ sha: string | null; committed: boolean }>('/api/config/uncommitted/commit', { method: 'POST', body: JSON.stringify({ note: note?.trim() || null }) }),
  servers: () => request<ServerConfigCopy[]>('/api/config/servers'),
  send: (server: string) => request<ServerConfigCopy>(`/api/config/servers/${encodeURIComponent(server)}/send`, { method: 'POST' }),
  revert: (sha: string) => request<{ sha: string | null }>(`/api/config/commits/${encodeURIComponent(sha)}/revert`, { method: 'POST' }),
}

/** Who made a commit, as the history says it: the console's own changes are said as such. */
export const commitAuthor = (c: ConfigCommit) => (c.authorId === 'console' ? 'The console' : c.author)

/** What happened to a file, in a word a person reads. */
export function changeWord(kind: string): string {
  switch (kind.toLowerCase()) {
    case 'added': return 'added'
    case 'deleted': return 'deleted'
    case 'renamed': return 'renamed'
    default: return 'changed'
  }
}

/** The short form of a commit's id the screen shows. */
export const shortSha = (sha: string) => sha.slice(0, 7)

/** How a server stands with its part, in a few words a person reads. */
export function copyState(s: ServerConfigCopy): string {
  if (!s.keepsCopy) return 'keeps no copy'
  if (!s.checkedAt) return 'not checked yet'
  if (s.behind) return s.reachable ? 'behind' : 'behind, not reachable'
  return s.reachable ? 'up to date' : 'up to date when last reached'
}
