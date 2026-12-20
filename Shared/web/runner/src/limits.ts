import type { GroupLimits, LimitValues } from './api'

/** One row of the limits form: the default, the ceiling, or a package's own ceiling, each field as typed. */
export interface LimitRow { key: 'default' | 'ceiling' | 'package'; name: string; timeout: string; memory: string; cpu: string }

const timeoutRule = /^\d+(\.\d+)?(ms|s|m|h|d)$/
const nameRule = /^[a-z0-9][a-z0-9_-]{0,63}$/

function rowOf(key: LimitRow['key'], name: string, values: LimitValues | undefined): LimitRow {
  return { key, name, timeout: values?.timeout ?? '', memory: values?.memory_mb?.toString() ?? '', cpu: values?.cpu?.toString() ?? '' }
}

/** The form's rows for the limits the runner holds: the default, the ceiling, then each package by name. */
export function limitRows(limits: GroupLimits | undefined): LimitRow[] {
  const packages = Object.keys(limits?.packages ?? {}).sort()
  return [rowOf('default', '', limits?.default), rowOf('ceiling', '', limits?.ceiling), ...packages.map(p => rowOf('package', p, limits?.packages[p]))]
}

/** The limits the rows say, or the first problem in them, in the words the runner would use. A package row left empty is left out. */
export function limitsOf(rows: LimitRow[]): { limits: GroupLimits } | { problem: string } {
  const limits: GroupLimits = { default: {}, ceiling: {}, packages: {} }
  for (const row of rows) {
    const where = row.key === 'package' ? `the package ${row.name || '(no name)'}` : `the ${row.key}`
    const values: LimitValues = {}
    const timeout = row.timeout.trim(), memory = row.memory.trim(), cpu = row.cpu.trim()
    if (timeout) {
      if (!timeoutRule.test(timeout)) return { problem: `The time of ${where} is a number and a unit: 30m, 4h, 1d.` }
      values.timeout = timeout
    }
    if (memory) {
      if (!/^\d+$/.test(memory) || Number(memory) <= 0) return { problem: `The memory of ${where} is a whole number of MiB above zero.` }
      values.memory_mb = Number(memory)
    }
    if (cpu) {
      if (!/^\d+(\.\d+)?$/.test(cpu) || Number(cpu) <= 0) return { problem: `The CPU of ${where} is a number of cores above zero (1.5).` }
      values.cpu = Number(cpu)
    }
    if (row.key === 'package') {
      if (!timeout && !memory && !cpu && !row.name.trim()) continue
      const name = row.name.trim()
      if (!nameRule.test(name)) return { problem: `'${name}' is not a package name: 1 to 64 lowercase letters, digits, '-' or '_'.` }
      if (name in limits.packages) return { problem: `The package ${name} is named twice.` }
      limits.packages[name] = values
    } else {
      limits[row.key] = values
    }
  }
  return { limits }
}

/** What a field left empty means, shown in it: a default falls back to the built-in one, a ceiling to the default, a package's ceiling to the group's. */
export function placeholderOf(row: LimitRow, field: 'timeout' | 'memory' | 'cpu', builtIn: LimitValues, rows: LimitRow[]): string {
  const value = (r: LimitRow | undefined) => (r ? (field === 'timeout' ? r.timeout : field === 'memory' ? r.memory : r.cpu).trim() : '')
  const fallback = field === 'timeout' ? builtIn.timeout : field === 'memory' ? builtIn.memory_mb?.toString() : builtIn.cpu?.toString()
  const byDefault = value(rows.find(r => r.key === 'default')) || fallback || 'none'
  if (row.key === 'default') return fallback ?? 'none'
  if (row.key === 'ceiling') return byDefault
  return value(rows.find(r => r.key === 'ceiling')) || byDefault
}
