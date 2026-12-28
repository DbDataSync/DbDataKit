import { parseYaml } from '@dbdatakit/shell'
import { describe, expect, it } from 'vitest'
import { nativeModelOf, nativeSqlPath, writeModelColumns } from './nativeModel'

const model = `name: src.nums
kind:
  native:
    query: SELECT n, s FROM t
connections: [warehouse]
columns:
  - {name: n, type: BIGINT, description: the number}
`

describe('a native model', () => {
  it('gives its query and connection, and a model of another kind gives nothing', () => {
    expect(nativeModelOf('models/src/nums.yml', model)).toEqual({ query: 'SELECT n, s FROM t', connections: ['warehouse'] })
    expect(nativeModelOf('models/src/fixed.yml', 'name: src.fixed\nkind: native\n')).toEqual({ query: null, connections: [] })
    expect(nativeSqlPath('models/src/fixed.yml')).toBe('models/src/fixed.native.sql')
    expect(nativeModelOf('models/marts/orders.yml', 'name: marts.orders\nkind: full\n')).toBeNull()
    expect(nativeModelOf('models/marts/_dbdatabuild.yml', 'kind: native\n')).toBeNull()
  })
  it('gets the described columns in the query order with their logical types, keeps what a column declared and leaves a column with no type out', () => {
    const out = writeModelColumns(model, [
      { name: 'n', type: 'INTEGER', nullable: false, reason: '' },
      { name: 's', type: 'VARCHAR(10)', nullable: true, reason: '' },
      { name: 'g', type: null, nullable: true, reason: 'geography has no logical type' },
    ])
    expect((parseYaml(out).value as { columns: unknown[] }).columns).toEqual([
      { name: 'n', type: 'INTEGER', description: 'the number', nullable: false },
      { name: 's', type: 'VARCHAR(10)' },
    ])
    expect(out).toContain('query: SELECT n, s FROM t')
  })
})
