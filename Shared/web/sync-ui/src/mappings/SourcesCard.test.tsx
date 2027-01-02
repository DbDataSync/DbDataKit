import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { SourcesCard, sourceNameOf, sourcesProblems, withSourceAdded } from './SourcesCard'
import type { SourceTableSpec } from '../types'

const east: SourceTableSpec = { connectionName: 'east', database: null, schema: 'pos', table: 'orders', filter: null, query: null }
const west: SourceTableSpec = { connectionName: 'west', database: null, schema: 'pos', table: 'orders_w', filter: null, query: null, name: 'store_west' }

function render(sources: SourceTableSpec[], sourceColumn: { name: string; type?: string | null } | null): string {
  return renderToStaticMarkup(
    <SourcesCard sources={sources} sourceColumn={sourceColumn} connections={[{ name: 'east' }, { name: 'west' }]} inheritedConnection={null} onChange={() => {}} onMismatchChange={() => {}} />)
}

describe('a mapping\'s sources', () => {
  it('names a source by its own name, else its connection, else the replication\'s', () => {
    expect(sourceNameOf(west, 'shop')).toBe('store_west')
    expect(sourceNameOf(east, 'shop')).toBe('east')
    expect(sourceNameOf({ ...east, connectionName: null }, 'shop')).toBe('shop')
  })

  it('adds a source with the last one\'s schema and table and starts a source column', () => {
    const added = withSourceAdded([east], null)
    expect(added.sources).toHaveLength(2)
    expect(added.sources[1]).toMatchObject({ connectionName: null, schema: 'pos', table: 'orders' })
    expect(added.sourceColumn).toEqual({ name: 'source_name' })
    expect(withSourceAdded([east], { name: 'store_id', type: 'varchar(10)' }).sourceColumn).toEqual({ name: 'store_id', type: 'varchar(10)' })
  })

  it('says what stops several sources from saving: no source column, or two sources with one name', () => {
    expect(sourcesProblems([east], null, null)).toEqual([])
    expect(sourcesProblems([east, west], null, null)).toEqual(['A mapping of several sources needs a source column to tell their rows apart.'])
    expect(sourcesProblems([east, { ...west, name: 'east' }], { name: 'store_id' }, null)).toEqual(["Two sources are named 'east'."])
    expect(sourcesProblems([east, west], { name: 'store_id' }, null)).toEqual([])
  })

  it('edits each source past the first and the source column, and leaves the first one\'s table to the source side', () => {
    const html = render([east, west], { name: 'store_id', type: 'varchar(10)' })
    expect(html).toContain('data-testid="source-column-name"')
    expect(html).toContain('value="store_id"')
    expect(html).toContain('data-testid="source-table-1"')
    expect(html).toContain('value="orders_w"')
    expect(html).not.toContain('data-testid="source-table-0"')
    expect(html).toContain('data-testid="source-remove-1"')
    expect(html).not.toContain('data-testid="source-remove-0"')
  })

  it('shows only the button to add a source while the mapping has one source and no source column', () => {
    const html = render([east], null)
    expect(html).not.toContain('sources-table')
    expect(html).toContain('data-testid="source-add"')
  })

  it('says what a source that does not match does, fail unless the mapping says skip', () => {
    expect(render([east], null)).toContain('data-testid="source-on-mismatch"')
    expect(render([east], null)).toMatch(/<option value="fail" selected="">/)
    const html = renderToStaticMarkup(
      <SourcesCard sources={[east]} sourceColumn={null} connections={[]} inheritedConnection={null} onChange={() => {}} onMismatch="skip" onMismatchChange={() => {}} />)
    expect(html).toMatch(/<option value="skip" selected="">/)
  })
})
