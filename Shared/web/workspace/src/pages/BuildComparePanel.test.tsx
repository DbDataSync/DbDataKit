import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { compareInputs, compareProblem, EMPTY_COMPARE, MAX_SAMPLE_ROWS, type CompareData } from '../buildCompare'
import { CompareResultView } from './BuildComparePanel'

const base: CompareData = {
  connection: 'w', against_connection: null, left: { table: 'm.a', rows: 3, columns: 2 }, right: { table: 'm.b', rows: 3, columns: 2 }, key: { columns: ['id'], source: 'grain' },
  schema: { compared_columns: ['id', 'amount'], only_left: [], only_right: [], not_compared: [], type_differences: [] },
  duplicate_keys: { left: 0, right: 0 }, rows: { compared: true, only_left: 0, only_right: 0, matched: 3, differing: 1, differing_by_column: { amount: 1 }, partial: null },
  column_stats: [{ column: 'amount', left_non_null: 3, right_non_null: 3 }], samples: null, identical: false,
}

describe('a comparison of two tables', () => {
  it('shows the counts and columns and no value when none was asked for', () => {
    const html = renderToStaticMarkup(<CompareResultView data={base} />)
    expect(html).toContain('data-column="amount"')
    expect(html).not.toContain('wsp-compare-samples')
    expect(html).not.toContain('Smallest and largest')
  })
  it('shows the sample rows and the smallest and largest values when they were', () => {
    const html = renderToStaticMarkup(<CompareResultView data={{ ...base, column_stats: [{ column: 'amount', left_non_null: 3, right_non_null: 3, left_min: '1.00', left_max: '9.00', right_min: '1.00', right_max: null }], samples: { only_left: [], only_right: [], differing: [{ key: { id: '1' }, columns: { amount: { left: '40.00', right: null } } }] } }} />)
    expect(html).toContain('1.00 .. 9.00')
    expect(html).toContain('amount 40.00 -&gt; NULL')
  })
  it('asks only for what is set and says why it cannot run', () => {
    const form = { ...EMPTY_COMPARE, connection: 'w', table: 'm.a', against: 'm.b' }
    expect(compareInputs(form)).toEqual({ connection: 'w', table: 'm.a', against: 'm.b' })
    expect(compareInputs({ ...form, showValues: true, limit: '5', excludeColumns: 'x' })).toEqual({ connection: 'w', table: 'm.a', against: 'm.b', exclude_columns: 'x', show_values: 'true', limit: '5' })
    expect(compareInputs({ ...form, showValues: true, limit: '' })).not.toHaveProperty('limit')
    expect(compareProblem({ ...form, showValues: true, limit: String(MAX_SAMPLE_ROWS + 1) })).toContain(`1 to ${MAX_SAMPLE_ROWS}`)
    expect(compareProblem(form)).toBeNull()
    expect(compareProblem({ ...form, against: '' })).toContain('compared with')
    expect(compareProblem({ ...form, showValues: true, limit: '101' })).toContain('1 to 100')
  })
})
