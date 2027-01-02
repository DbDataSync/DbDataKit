import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { TargetsCard, targetNameOf, targetsProblems, withTargetAdded } from './TargetsCard'
import type { TableSpec } from '../types'

const warehouse: TableSpec = { connectionName: 'warehouse', database: null, schema: 'dbo', table: 'orders' }
const reporting: TableSpec = { connectionName: 'reports', database: null, schema: 'public', table: 'sales', name: 'reporting' }

function render(targets: TableSpec[]): string {
  return renderToStaticMarkup(
    <TargetsCard targets={targets} connections={[{ name: 'warehouse' }, { name: 'reports' }]} inheritedConnection={null} onChange={() => {}} />)
}

describe('a mapping\'s targets', () => {
  it('names a target by its own name, else its connection, else the replication\'s', () => {
    expect(targetNameOf(reporting, 'dw')).toBe('reporting')
    expect(targetNameOf(warehouse, 'dw')).toBe('warehouse')
    expect(targetNameOf({ ...warehouse, connectionName: null }, 'dw')).toBe('dw')
  })

  it('adds a target with the last one\'s schema and table, and no connection yet', () => {
    const added = withTargetAdded([warehouse])
    expect(added).toHaveLength(2)
    expect(added[1]).toMatchObject({ connectionName: null, schema: 'dbo', table: 'orders', name: '' })
  })

  it('says what stops several targets from saving: a target with no table or no connection, and not two targets of one name', () => {
    expect(targetsProblems([warehouse, reporting], null)).toEqual([])
    expect(targetsProblems([warehouse, { ...reporting, name: 'warehouse' }], null)).toEqual([])
    expect(targetsProblems([warehouse, { ...reporting, table: ' ' }], null)).toEqual(['Each target needs a table.'])
    expect(targetsProblems([warehouse, { ...reporting, name: null, connectionName: null }], null)).toEqual(['Each target needs a connection.'])
  })

  it('edits each target past the first and leaves the first one\'s table to the target side', () => {
    const html = render([warehouse, reporting])
    expect(html).toContain('data-testid="target-table-1"')
    expect(html).toContain('value="sales"')
    expect(html).toContain('value="reporting"')
    expect(html).not.toContain('data-testid="target-table-0"')
    expect(html).toContain('data-testid="target-name-0"')
    expect(html).toContain('data-testid="target-remove-1"')
    expect(html).not.toContain('data-testid="target-remove-0"')
  })

  it('shows only the button to add a target while the mapping has one target', () => {
    const html = render([warehouse])
    expect(html).not.toContain('targets-table')
    expect(html).toContain('data-testid="target-add"')
  })

  it('shows no buttons to change targets on a draft that cannot be edited', () => {
    const html = renderToStaticMarkup(<TargetsCard targets={[warehouse, reporting]} connections={[]} inheritedConnection={null} onChange={() => {}} editable={false} />)
    expect(html).not.toContain('data-testid="target-add"')
    expect(html).not.toContain('data-testid="target-remove-1"')
  })
})
