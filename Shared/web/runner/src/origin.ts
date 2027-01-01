/** The draft a version was published from: the console's server of the Workspace, the workspace, the project in it and the draft. */
export interface WorkspaceOrigin { instance: string; workspace: string; project: string; draft: string }

/** The token a Workspace puts at the end of a version's note (`DeployOrigin.Token`, `DbDataKit.Deploy`): `[workspace:<instance>/<workspace>/<project>/<draft>]`, each part escaped as a URL path segment. */
const Token = /\[workspace:([^/\]\s]+)\/([^/\]\s]+)\/([^/\]\s]+)\/([^/\]\s]+)\]/

function decode(part: string): string | null {
  try { return decodeURIComponent(part) } catch { return null }
}

/** The origin a note names, or null when it names none (a version published by a command line, or by hand). */
export function workspaceOriginOf(note: string | null | undefined): WorkspaceOrigin | null {
  const m = note ? Token.exec(note) : null
  if (!m) return null
  const [instance, workspace, project, draft] = [decode(m[1]), decode(m[2]), decode(m[3]), decode(m[4])]
  return instance && workspace && project && draft ? { instance, workspace, project, draft } : null
}

/** The note without the token, for reading. */
export const noteText = (note: string | null | undefined): string => (note ?? '').replace(Token, '').trim()

/** The key the Workspace's screens name the project by: `<workspace>/<project>`, or the name alone when the workspace has the same name. */
export const originProjectKey = (o: WorkspaceOrigin): string => (o.workspace === o.project ? o.project : `${o.workspace}/${o.project}`)

/** The console's address of the draft's Runs tab. */
export const workspaceRunsLink = (o: WorkspaceOrigin): string =>
  `/servers/${encodeURIComponent(o.instance)}/${encodeURIComponent(originProjectKey(o))}/${encodeURIComponent(o.draft)}?tab=runs`
