import { schemaFor, type EditorDiagnostic, type SchemaAssociation } from '@dbdatakit/shell'
import type { CheckDiagnostic } from './api'
import { buildSchemaOf } from './buildSchemas'
import { PROJECT_KIND } from './projectKinds'

/** The structured editors a draft's file can have beside the plain text one (plan 33 SC21d, SC22d): a form made from a schema, over the same text as the YAML. */
export type EditorKind = 'store-model' | 'sync-task' | 'sync-mapping' | 'sync-connection' | 'build-file' | 'integration-manifest' | 'downloaded-dependencies' | 'table-file' | 'kind-form'

/**
 * Which structured editor a file of a project of this kind gets, by where the kind keeps it; null for a file that is edited as text only. `forms` are
 * the forms the server says the kind has (`ProjectKindInfo.files`): a kind added by the recipe gets the form of its schema for a file they match.
 */
export function editorKindOf(projectKind: string | undefined, path: string, forms: readonly SchemaAssociation[] = []): EditorKind | null {
  if (!/\.ya?ml$/i.test(path)) return null
  const built = builtInEditorOf(projectKind, path)
  if (built !== null) return built
  return schemaFor(forms, path) ? 'kind-form' : null
}

// the editors of the kinds whose forms are in this package or a web package of their own
function builtInEditorOf(projectKind: string | undefined, path: string): EditorKind | null {
  if (tableFileOf(projectKind, path)) return 'table-file'
  if (projectKind === PROJECT_KIND.build) return buildSchemaOf(path) ? 'build-file' : null
  if (projectKind === PROJECT_KIND.store) return /^models\/(?:[^/]+\/)*[^/]+$/.test(path) ? 'store-model' : null
  if (projectKind === PROJECT_KIND.integration) return path === 'package.yaml' ? 'integration-manifest' : path === 'downloaded-dependencies.yaml' ? 'downloaded-dependencies' : null
  if (projectKind === PROJECT_KIND.sync) {
    if (/^config\/replications\/[^/]+\/task\.ya?ml$/i.test(path)) return 'sync-task'
    if (/^config\/replications\/[^/]+\/table-mappings\/[^/]+$/.test(path)) return 'sync-mapping'
    if (/^config\/connections\/[^/]+$/.test(path)) return 'sync-connection'
  }
  return null
}

/**
 * The table a table file of a project holds, when the path is one: `samples/<schema>/<table>.yaml` in a build, store or sync project, or
 * `seeds/<schema>/<table>.yaml` in a build or store project (a sync project's tables are its replication's, so it has no seeds). The folder `files/`
 * holds data files that queries read, never a table file.
 */
export function tableFileOf(projectKind: string | undefined, path: string): { folder: 'samples' | 'seeds'; table: string } | null {
  const m = /^(samples|seeds)\/([^/]+)\/([^/]+)\.ya?ml$/i.exec(path)
  if (!m || m[2] === 'files') return null
  const folder = m[1]!.toLowerCase() as 'samples' | 'seeds'
  const kinds: string[] = folder === 'samples' ? [PROJECT_KIND.build, PROJECT_KIND.store, PROJECT_KIND.sync] : [PROJECT_KIND.build, PROJECT_KIND.store]
  return projectKind && kinds.includes(projectKind) ? { folder, table: `${m[2]}.${m[3]}` } : null
}

/** What the code editor marks for a file: the findings of the check that name this file (or no file at all), a finding with no line on the first line. */
export function markersFor(path: string, diagnostics: readonly CheckDiagnostic[]): EditorDiagnostic[] {
  return diagnostics.filter((d) => d.file === path || d.file === null).map((d) => ({ line: d.line && d.line > 0 ? d.line : 1, column: 1, message: `${d.code}: ${d.message}`, severity: d.severity }))
}

/** The findings of the file itself, and apart those about other files (each has a button in the Check tab). */
export function splitFindings(path: string, diagnostics: readonly CheckDiagnostic[]): { here: CheckDiagnostic[]; elsewhere: CheckDiagnostic[] } {
  const here = diagnostics.filter((d) => d.file === path || d.file === null)
  return { here, elsewhere: diagnostics.filter((d) => !here.includes(d)) }
}

export type LiveState = 'checking' | 'stale' | 'failed' | 'current'

/** How far the check beside an editor has got: the answer is about `checkedText`, which is not the text on screen once the person types on. */
export function liveState(input: { text: string; checkedText: string | null; failed: string | null; running: boolean }): LiveState {
  if (input.failed) return 'failed'
  if (input.running) return 'checking'
  return input.checkedText === input.text ? 'current' : 'stale'
}

/** The words for the check beside an editor, by how far it has got. */
export function liveWord(state: LiveState, errors: number, warnings: number): string {
  if (state === 'checking') return 'Saving to the draft and checking...'
  if (state === 'stale') return 'Checking a moment after you stop typing.'
  if (state === 'failed') return 'The check did not run.'
  const plural = (n: number, word: string) => `${n} ${word}${n === 1 ? '' : 's'}`
  if (errors > 0) return `${plural(errors, 'problem')} to fix${warnings ? `, ${plural(warnings, 'warning')}` : ''}.`
  return warnings > 0 ? `Sound, with ${plural(warnings, 'warning')}.` : 'The draft is sound.'
}
