import { describe, expect, it } from 'vitest'
import { storeEntityColumns, storeModelPathOf } from './tableModel'

const model = `schemaVersion: 2
name: mdm
storage: {connection: mdm}
entities:
  territory:
    key: [code]
    attributes:
      code: {type: VARCHAR(10), required: true}
      name: {type: VARCHAR(100)}
      tier: {type: VARCHAR(10), allowed: [gold, silver]}
`

describe('a store project types a table file by its entity', () => {
  it('finds the model file named after the schema', () => {
    expect(storeModelPathOf('mdm.territory', ['models/mdm.yaml', 'samples/mdm/territory.yaml'])).toBe('models/mdm.yaml')
    expect(storeModelPathOf('other.territory', ['models/mdm.yaml'])).toBeNull()
  })

  it('reads the entity attributes as grid columns, the key and required ones taking no NULL', () => {
    const columns = storeEntityColumns(model, 'territory')!
    expect(columns.map((c) => [c.name, c.type, c.nullable, c.key])).toEqual([
      ['code', 'VARCHAR(10)', false, true], ['name', 'VARCHAR(100)', true, false], ['tier', 'VARCHAR(10)', true, false],
    ])
    expect(columns[2]!.allowed).toEqual(['gold', 'silver'])
    expect(storeEntityColumns(model, 'missing')).toBeNull()
  })
})
