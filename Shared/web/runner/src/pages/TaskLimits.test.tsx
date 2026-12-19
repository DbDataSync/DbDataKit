import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { limitRows } from '../limits'
import { TaskLimitsView, type TaskLimitsViewProps } from './TaskLimits'

const rows = limitRows({ default: { timeout: '1h' }, ceiling: { memory_mb: 4096 }, packages: { 'nightly-load': { memory_mb: 8192 } } })
const props = (over: Partial<TaskLimitsViewProps> = {}): TaskLimitsViewProps =>
  ({ rows, builtIn: { timeout: '1h', memory_mb: 2048 }, changed: false, canEdit: true, saving: false, error: null, onRow: () => {}, onAddPackage: () => {}, onSave: () => {}, ...over })
const html = (over?: Partial<TaskLimitsViewProps>) => renderToStaticMarkup(TaskLimitsView(props(over)))

describe('the limits card', () => {
  it('shows the default, the ceiling and each package, with what an empty field means', () => {
    const text = html()
    expect(text.match(/runner-limits-row/g)).toHaveLength(3)
    expect(text).toContain('data-key="package" data-name="nightly-load"')
    expect(text).toContain('value="8192"')
    expect(text).toContain('placeholder="1h"')   // the ceiling's time is the default's
  })
  it('saves only a change that reads, and says what is wrong', () => {
    expect(html()).toMatch(/data-testid="runner-limits-save"[^>]*disabled|disabled[^>]*data-testid="runner-limits-save"/)
    const bad = html({ changed: true, rows: [{ ...rows[0], timeout: 'soon' }] })
    expect(bad).toContain('runner-limits-problem')
    expect(bad).toContain('The time of the default is a number and a unit')
  })
  it('lets only an administrator change it', () => {
    expect(html({ canEdit: false })).toContain('needs the admin role')
  })
})
