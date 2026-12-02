import { describe, expect, it } from 'vitest'
import { pastedInserts } from './fields'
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
