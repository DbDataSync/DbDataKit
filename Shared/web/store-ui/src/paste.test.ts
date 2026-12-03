import { describe, expect, it } from 'vitest'
import { pasteLabel } from './controls'
import { pastedInserts, pastedKeys, pastedRows, pastePlan, rowIdOf } from './fields'
import { territory } from './testing'

describe('rows pasted into an entity grid', () => {
  it('make one insert per row, read as the grid reads a cell, empty cells left to the model', () => {
    const changes = pastedInserts(territory, territory.attributes, [['EU', 'Europe', 'gold', 'TRUE', '10.5'], [null, null, null, null, null], ['NA', 'North', null, '0', null]])
    expect(changes).toEqual([
      { action: 'insert', entity: 'territory', values: { code: 'EU', name: 'Europe', tier: 'gold', active: true, quota: 10.5 } },
      { action: 'insert', entity: 'territory', values: { code: 'NA', name: 'North', active: false } },
    ])
  })

  it('send nothing while a cell does not parse', () => {
    expect(pastedInserts(territory, territory.attributes, [['EU', 'Europe', null, null, 'lots']])).toBeNull()
  })

  it('follow the columns the grid shows', () => {
    const shown = territory.attributes.filter((a) => a.name === 'name' || a.name === 'code').reverse()
    expect(pastedInserts(territory, shown, [['Europe', 'EU']])).toEqual([{ action: 'insert', entity: 'territory', values: { name: 'Europe', code: 'EU' } }])
  })
})

describe('pasted rows whose key exists', () => {
  const stored = (values: Record<string, unknown>, version: number) => ({ values, version, valid_from: null, valid_to: null })

  it('update the stored row on its version, the others are inserts, and equal rows write nothing', () => {
    const read = pastedRows(territory.attributes, [['EU', 'Europe West', 'gold', 'TRUE', '10.5'], ['NA', 'North', null, '0', null], ['AS', 'Asia', null, null, null]])!
    const rows = new Map([
      [rowIdOf(territory, { code: 'EU' }), stored({ code: 'EU', name: 'Europe', tier: 'gold', active: true, quota: 10.5 }, 3)],
      [rowIdOf(territory, { code: 'AS' }), stored({ code: 'AS', name: 'Asia', tier: null, active: null, quota: null }, 1)],
    ])
    expect(pastedKeys(territory, read)).toEqual([{ code: 'EU' }, { code: 'NA' }, { code: 'AS' }])
    const plan = pastePlan(territory, read, rows)
    expect(plan).toEqual({
      changes: [
        { action: 'update', entity: 'territory', key: { code: 'EU' }, expected_version: 3, values: { name: 'Europe West' } },
        { action: 'insert', entity: 'territory', values: { code: 'NA', name: 'North', active: false } },
      ],
      inserts: 1, updates: 1, unchanged: 1,
    })
  })

  it('clear a value with an empty cell, as the row form does', () => {
    const read = pastedRows(territory.attributes, [['EU', 'Europe', null, 'TRUE', '10.5']])!
    const rows = new Map([[rowIdOf(territory, { code: 'EU' }), stored({ code: 'EU', name: 'Europe', tier: 'gold', active: true, quota: 10.5 }, 2)]])
    expect(pastePlan(territory, read, rows).changes).toEqual([{ action: 'update', entity: 'territory', key: { code: 'EU' }, expected_version: 2, values: { tier: null } }])
  })

  it('are inserts when the grid does not show the key', () => {
    const shown = territory.attributes.filter((a) => a.name === 'name')
    const read = pastedRows(shown, [['Europe']])!
    expect(pastedKeys(territory, read)).toEqual([])
    expect(pastePlan(territory, read, new Map()).inserts).toBe(1)
  })
})

describe('the paste button', () => {
  it('says what it adds and what it updates', () => {
    expect(pasteLabel(2, 0)).toBe('Add 2 rows')
    expect(pasteLabel(1, 3)).toBe('Add 1 row, update 3 rows')
    expect(pasteLabel(0, 1)).toBe('Update 1 row')
    expect(pasteLabel(0, 0)).toBe('Nothing to change')
  })
})
