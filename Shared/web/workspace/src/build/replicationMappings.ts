import { parseYaml, removeAt, setAt } from '@dbdatakit/shell'
import { PROJECT_KIND } from '../projectKinds'

/**
 * A mapped model may name the replication mapping of a Sync project of its workspace that writes its table (`replication: <sync project>/<replication>/<mapping>`); the model then takes its name, columns and grain
 * from the mapping. These list the mappings a draft offers and read and write the reference in a model's text.
 * Design: DbDataBuild/docs/models.md#reading-the-table-a-replication-mapping-writes
 */

/** The key a model names the mapping with. */
export const REPLICATION_KEY = 'replication'

/** The Sync projects `workspace.yaml` lists, each with its folder in the repository (`.` for the root). A text that does not read lists none. */
export function syncProjectsOf(workspaceYaml: string): { name: string; path: string }[] {
  const root = parseYaml(workspaceYaml).value as { projects?: unknown } | undefined
  const projects = root?.projects
  if (typeof projects !== 'object' || projects === null || Array.isArray(projects)) return []
  return Object.entries(projects as Record<string, unknown>)
    .filter(([, p]) => typeof p === 'object' && p !== null && (p as { kind?: unknown }).kind === PROJECT_KIND.sync && typeof (p as { path?: unknown }).path === 'string')
    .map(([name, p]) => ({ name, path: (p as { path: string }).path }))
}

/** Every mapping of those projects, `<project>/<replication>/<mapping>` in order, read from the paths of the draft's files (`<folder>/config/replications/<r>/table-mappings/<m>.yaml`). */
export function replicationMappingsOf(workspaceYaml: string, paths: readonly string[]): string[] {
  const found: string[] = []
  for (const project of syncProjectsOf(workspaceYaml)) {
    const prefix = project.path === '.' ? '' : `${project.path}/`
    for (const path of paths) {
      if (!path.startsWith(prefix)) continue
      const m = /^config\/replications\/([^/]+)\/table-mappings\/([^/]+)\.ya?ml$/.exec(path.slice(prefix.length))
      if (m) found.push(`${project.name}/${m[1]}/${m[2]}`)
    }
  }
  return [...new Set(found)].sort()
}

/** Whether a Build file is a model definition that can name a mapping: a `models/*.yml` that is not a folder file and is mapped or says no kind. */
export function canNameMapping(path: string, text: string): boolean {
  if (!/^models\/(?!.*(^|\/)_).*\.ya?ml$/.test(path)) return false
  const kind = (parseYaml(text).value as { kind?: unknown } | undefined)?.kind
  return kind === undefined || kind === null || kind === 'mapped' || (typeof kind === 'object' && 'mapped' in (kind as object))
}

/** The mapping the model's text names, or null. */
export function replicationOf(text: string): string | null {
  const value = (parseYaml(text).value as Record<string, unknown> | undefined)?.[REPLICATION_KEY]
  return typeof value === 'string' && value !== '' ? value : null
}

/**
 * The model's text naming `reference`: the keys the mapping now gives (`columns`, `grain`, `indexes`, `foreign_keys`) and a `name` of its own leave the file, since the check refuses them beside a reference.
 * Null for `reference` takes the reference out and leaves the rest as it is.
 */
export function writeReplication(text: string, reference: string | null): string {
  if (reference === null) return replicationOf(text) === null ? text : removeAt(text, [REPLICATION_KEY])
  let next = setAt(text, [REPLICATION_KEY], reference)
  const root = parseYaml(next).value as Record<string, unknown> | undefined
  for (const key of ['columns', 'grain', 'indexes', 'foreign_keys', 'name']) if (root !== undefined && key in root) next = removeAt(next, [key])
  return next
}
