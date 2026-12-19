import { describe, expect, it } from 'vitest'
import { limitRows, limitsOf, placeholderOf } from './limits'

describe('the limits of the group', () => {
  const held = { default: { timeout: '1h' }, ceiling: { timeout: '4h', memory_mb: 4096 }, packages: { 'nightly-load': { memory_mb: 8192 } } }

  it('shows the default, the ceiling and each package as rows, and reads them back unchanged', () => {
    const rows = limitRows(held)
    expect(rows.map(r => r.key)).toEqual(['default', 'ceiling', 'package'])
    expect(rows[2]).toMatchObject({ name: 'nightly-load', memory: '8192', timeout: '' })
    expect(limitsOf(rows)).toEqual({ limits: held })
  })

  it('leaves out a package row left empty and refuses what the runner would refuse', () => {
    const rows = limitRows(held)
    expect(limitsOf([...rows, { key: 'package', name: '', timeout: '', memory: '', cpu: '' }])).toEqual({ limits: held })
    expect(limitsOf([{ ...rows[0], timeout: 'forever' }])).toEqual({ problem: 'The time of the default is a number and a unit: 30m, 4h, 1d.' })
    expect(limitsOf([{ ...rows[1], memory: '1.5' }])).toMatchObject({ problem: expect.stringContaining('whole number of MiB') })
    expect(limitsOf([{ ...rows[2], name: 'Nightly' }])).toMatchObject({ problem: expect.stringContaining("'Nightly' is not a package name") })
    expect(limitsOf([rows[2], rows[2]])).toMatchObject({ problem: 'The package nightly-load is named twice.' })
  })

  it('says in an empty field what applies there', () => {
    const rows = limitRows({ default: {}, ceiling: {}, packages: { load: {} } })
    const builtIn = { timeout: '1h', memory_mb: 2048 }
    expect(placeholderOf(rows[0], 'memory', builtIn, rows)).toBe('2048')
    expect(placeholderOf(rows[1], 'timeout', builtIn, rows)).toBe('1h')
    expect(placeholderOf(rows[1], 'cpu', builtIn, rows)).toBe('none')
    const set = limitRows(held)
    expect(placeholderOf(set[2], 'timeout', builtIn, set)).toBe('4h')
  })
})
