import { parseYaml } from '@dbdatakit/shell'
import { describe, expect, it } from 'vitest'
import { canNameMapping, replicationMappingsOf, replicationOf, syncProjectsOf, writeReplication } from './replicationMappings'

const layout = `schema: workspace/1
projects:
  erp-sync: {kind: sync, path: sync/erp}
  models: {kind: build, path: models}
  root-sync: {kind: sync, path: .}
`

describe('the replication mappings a Build model can name', () => {
  it('are the mappings of the Sync projects the workspace file lists, by project, replication and mapping', () => {
    expect(syncProjectsOf(layout)).toEqual([{ name: 'erp-sync', path: 'sync/erp' }, { name: 'root-sync', path: '.' }])
    const paths = [
      'sync/erp/config/replications/erp/table-mappings/orders.yaml',
      'sync/erp/config/replications/erp/table-mappings/lines.yaml',
      'sync/erp/config/replications/erp/task.yaml',
      'models/models/dbo/orders.yml',
      'config/replications/crm/table-mappings/people.yml',
    ]
    expect(replicationMappingsOf(layout, paths)).toEqual(['erp-sync/erp/lines', 'erp-sync/erp/orders', 'root-sync/crm/people'])
    expect(replicationMappingsOf('not: [a layout', paths)).toEqual([])
  })

  it('are offered on a mapped model or one with no kind, never on a built or native one or a folder file', () => {
    expect(canNameMapping('models/dbo/orders.yml', 'kind: mapped\n')).toBe(true)
    expect(canNameMapping('models/dbo/orders.yml', 'replication: erp-sync/erp/orders\n')).toBe(true)
    expect(canNameMapping('models/marts/f.yml', 'name: marts.f\nkind: full\n')).toBe(false)
    expect(canNameMapping('models/src/n.yml', 'kind: native\n')).toBe(false)
    expect(canNameMapping('models/dbo/_dbdatabuild.yml', 'defaults: {kind: mapped}\n')).toBe(false)
  })

  it('are written as the reference, and the columns, grain, indexes, foreign keys and name the mapping gives leave the file', () => {
    const before = `name: dbo.orders
kind: mapped
connections: [warehouse]
grain: [order_id]
columns:
  - {name: order_id, type: BIGINT}
`
    const named = writeReplication(before, 'erp-sync/erp/orders')
    expect(replicationOf(named)).toBe('erp-sync/erp/orders')
    expect(parseYaml(named).value).toEqual({ kind: 'mapped', connections: ['warehouse'], replication: 'erp-sync/erp/orders' })
    expect(replicationOf(writeReplication(named, null))).toBeNull()
    expect(writeReplication(before, null)).toBe(before)
  })
})
