import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { cellId, type GridColumn } from './cells'
import { EditGrid } from './EditGrid'

const columns: GridColumn[] = [{ name: 'code', kind: 'string' }, { name: 'quota', kind: 'decimal' }]

describe('problems a host gives the edit grid', () => {
  it('mark and list their cells, after the cells’ own', () => {
    const markup = renderToStaticMarkup(<EditGrid columns={columns} rows={[[null, 'lots']]} onRows={() => {}} problems={new Map([[cellId(0, 0), 'A code is needed.'], [cellId(0, 1), 'Not used.']])} />)
    expect(markup).toContain('data-problem="A code is needed."')
    expect(markup).toContain('data-problem="A number."')
    expect(markup).not.toContain('Not used.')
    expect(markup).toContain('data-problems="2"')
  })
})
