import { renderToStaticMarkup } from 'react-dom/server'
import { MemoryRouter } from 'react-router-dom'
import { describe, expect, it } from 'vitest'
import type { TestRun } from '../api'
import { BuildTestRunView } from './BuildTestsPanel'

const draw = (run: TestRun) => renderToStaticMarkup(<MemoryRouter><BuildTestRunView run={run} onOpen={() => {}} /></MemoryRouter>)

describe('the tests of a build project', () => {
  it('show a failing test with its violating rows, NULL written as such, and how many more there are', () => {
    const html = draw({
      ok: false, message: '1 of 2 test(s) passed, 1 failed.', isolation: 'workspace', diagnostics: [],
      tests: [
        { file: 'tests/metadata/a.sql', name: 'a', status: 'pass', passed: true, message: null, milliseconds: 0, violations: 0, columns: [], rows: [] },
        { file: 'tests/models/marts/orders.yml', name: 'orders::adds up', status: 'fail', passed: false, message: '3 violation(s)', milliseconds: 0, violations: 3, columns: ['order_id', 'amount'], rows: [['1', null], ['2', '40.00']] },
      ],
    })
    expect(html).toContain('data-status="fail"')
    expect((html.match(/data-testid="wsp-build-test-row"/g) ?? []).length).toBe(2)
    expect(html).toContain('<td class="mono">NULL</td>')
    expect(html).toContain('and 1 more row')
  })
  it('say why no test ran, with the findings', () => {
    const html = draw({ ok: false, message: 'No test ran: the project has 1 error(s).', isolation: 'not-run', tests: [], diagnostics: [{ severity: 'error', code: 'DDB-101', message: 'bad', file: 'models/a.yml', line: 2 }] })
    expect(html).toContain('data-testid="wsp-build-test-finding"')
    expect(html).toContain('No test ran')
  })
})
