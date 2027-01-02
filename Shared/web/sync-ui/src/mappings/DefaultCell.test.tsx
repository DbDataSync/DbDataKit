import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { DefaultCell } from './ColumnMappingEditor'
import type { ColumnMapping } from '../types'

function render(mapping: ColumnMapping): string {
  return renderToStaticMarkup(<DefaultCell mapping={mapping} index={0} onChange={() => {}} />)
}

describe('a column\'s default for a source that lacks it', () => {
  const column: ColumnMapping = { sourceColumn: 'region', targetColumn: 'region' }

  it('shows the value, or none', () => {
    expect(render({ ...column, default: 'unknown' })).toContain('unknown')
    expect(render(column)).toContain('none')
  })

  it('shows NULL, checked, for defaultNull', () => {
    const html = render({ ...column, defaultNull: true })
    expect(html).toMatch(/type="checkbox"[^>]*checked=""/)
  })

  it('offers none on a column through a relationship', () => {
    expect(render({ ...column, relationship: 'customer' })).not.toContain('checkbox')
  })
})
