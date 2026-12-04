// The Libraries tab of a Sync draft: what the forms send to the Workspace server, which installs and removes with Sync's own code in its process, and the words of a library's validation, which runs on a
// Runner as the set's task `library-validate` (Design: docs/authoring-metadata.md#a-librarys-validation-runs-on-a-runner).
import type { LibraryValidation, SyncDriverInstall, SyncLibraryInstall } from './api'

/** The set's task that validates a library against one of the set's connections. */
export const LIBRARY_VALIDATE_TASK = 'library-validate'

/** The words of a NuGet version that is one exact version, never a range or a wildcard: a library install is pinned. */
const EXACT_VERSION = /^\d+(\.\d+){1,3}(-[0-9A-Za-z.-]+)?$/

/** The id of a library or a driver: letters, digits, `.`, `_` and `-`, starting with a letter or a digit. */
const NAME = /^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$/

/** Why a version cannot be installed, or null when it can. */
export function versionProblem(version: string): string | null {
  if (version.trim() === '') return 'Give the version: a library is installed at one exact version, never "latest".'
  return EXACT_VERSION.test(version.trim()) ? null : `'${version.trim()}' is not one exact version (1.2.3).`
}

/** Why an id cannot name a library or a driver, or null when it can. */
export function idProblem(id: string, what: 'library' | 'driver'): string | null {
  return NAME.test(id) ? null : `A ${what}'s id is letters, digits, ".", "_" and "-", starting with a letter or a digit.`
}

/**
 * What installing a library sends: the package ids typed (separated by spaces or commas; one catalog id such as `mysql-connector` stands for its package), the version and, when typed, the library's own id.
 * Returns the reason instead when the form cannot be sent.
 */
export function libraryInstallBody(packages: string, version: string, as: string): SyncLibraryInstall | string {
  const ids = packages.split(/[\s,]+/).filter((p) => p !== '')
  if (ids.length === 0) return 'Name a package (or a catalog id such as mysql-connector).'
  const bad = ids.find((p) => idProblem(p, 'library') !== null)
  if (bad) return `'${bad}' is not a package id.`
  const versionWhy = versionProblem(version)
  if (versionWhy) return versionWhy
  if (as.trim() !== '' && idProblem(as.trim(), 'library')) return idProblem(as.trim(), 'library')!
  return { packages: ids, version: version.trim(), ...(as.trim() !== '' ? { id: as.trim() } : {}) }
}

/**
 * What installing a driver sends: a descriptor driver from a template (or the minimal one when none is picked) with the library it uses, or a compiled driver when a package and its driver type are typed.
 * Returns the reason instead when the form cannot be sent.
 */
export function driverInstallBody(form: { id: string; version: string; template: string; library: string; package: string; driverType: string }): SyncDriverInstall | string {
  const id = form.id.trim()
  if (idProblem(id, 'driver')) return idProblem(id, 'driver')!
  const versionWhy = versionProblem(form.version)
  if (versionWhy) return versionWhy
  const compiled = form.package.trim() !== '' || form.driverType.trim() !== ''
  if (compiled) {
    if (form.package.trim() === '' || form.driverType.trim() === '') return 'A compiled driver names both its package and its driver type.'
    return { id, version: form.version.trim(), package: form.package.trim(), driver_type: form.driverType.trim() }
  }
  return { id, version: form.version.trim(), ...(form.template !== '' ? { template: form.template } : {}), ...(form.library.trim() !== '' ? { library: form.library.trim() } : {}) }
}

/** The sentence of a validation that ended: what was staged and written, or why not. */
export function validationLine(answer: LibraryValidation): string {
  return answer.ok
    ? `${answer.library} works on ${answer.connection}: ${answer.stagingProvider} staged and ${answer.writer} wrote ${answer.rowsWritten} row(s) in a scratch table, which was dropped again.`
    : `${answer.library} did not work on ${answer.connection}: ${answer.message ?? 'no reason was given.'}`
}
