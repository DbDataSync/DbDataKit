import { useMutation } from '@tanstack/react-query'
import { ErrorBanner } from '@dbdatakit/shell'
import { workspaceApi, type TestLine, type TestRun } from '../api'
import { FindingText } from './FindingText'

const LABEL: Record<string, string> = { pass: 'passed', fail: 'failed', warn: 'warned', error: 'could not run' }

/** One test with what it returned: a failing or warning test shows its violating rows in a table, one that could not run shows why. */
function TestLineView({ test, onOpen }: { test: TestLine; onOpen?: (path: string) => void }) {
  const status = test.status ?? (test.passed ? 'pass' : 'fail')
  const rows = test.rows ?? []
  const more = (test.violations ?? 0) - rows.length
  return (
    <li data-testid="wsp-build-test" data-name={test.name ?? test.file} data-status={status} style={{ marginBottom: 8 }}>
      <div className={status === 'pass' ? 'hint' : status === 'warn' ? 'warn' : 'error'}>
        <span className="mono">{test.name ?? test.file}</span>: {LABEL[status]}{test.message ? ` (${test.message})` : ''}
        {onOpen && test.file !== '' && <> <button type="button" className="btn-link mono" data-testid="wsp-build-test-open" onClick={() => onOpen(test.file)}>{test.file}</button></>}
      </div>
      {rows.length > 0 && (
        <table className="table" data-testid="wsp-build-test-rows">
          <thead><tr>{(test.columns ?? []).map((c) => <th key={c}>{c}</th>)}</tr></thead>
          <tbody>{rows.map((row, i) => <tr key={i} data-testid="wsp-build-test-row">{row.map((v, j) => <td key={j} className="mono">{v ?? 'NULL'}</td>)}</tr>)}</tbody>
        </table>
      )}
      {rows.length > 0 && more > 0 && <div className="hint">and {more} more row{more === 1 ? '' : 's'}</div>}
    </li>
  )
}

/** The result of a test run, drawn without a query so a test can render it: the sentence, the findings that stopped a run, then each test. */
export function BuildTestRunView({ run, onOpen }: { run: TestRun; onOpen?: (path: string) => void }) {
  return (
    <div data-testid="wsp-build-test-result" data-ok={String(run.ok)}>
      <div className={run.ok ? 'hint' : 'error'} data-testid="wsp-build-test-verdict">{run.message}</div>
      {run.tests.length === 0 && run.diagnostics.map((d, i) => <div key={i} className={d.severity === 'error' ? 'error' : 'hint'} data-testid="wsp-build-test-finding"><FindingText finding={d} /></div>)}
      <ul style={{ listStyle: 'none', padding: 0, margin: '8px 0 0' }}>
        {run.tests.map((t, i) => <TestLineView key={i} test={t} onOpen={onOpen} />)}
      </ul>
    </div>
  )
}

/**
 * The Tests tab of a Build project: runs the draft's metadata and model tests (`test run`) on what is saved in the draft, in the Workspace on an in-memory DuckDB. No database is read, so nothing needs a
 * build or a channel, and nothing is written.
 */
export function BuildTestsPanel({ project, id, onOpen }: { project: string; id: string; onOpen?: (path: string) => void }) {
  const tests = useMutation({ mutationFn: () => workspaceApi.runTests(project, id) })
  return (
    <div data-testid="wsp-build-tests">
      <div className="row" style={{ gap: 8, alignItems: 'center' }}>
        <button type="button" className="btn btn-primary" disabled={tests.isPending} data-testid="wsp-build-tests-run" onClick={() => tests.mutate()}>{tests.isPending ? 'Running...' : 'Run tests'}</button>
        <span className="hint">Runs the tests of <code>tests/metadata/</code> and <code>tests/models/</code> on saved files, with no database: a model test gives its own rows.</span>
      </div>
      <ErrorBanner error={tests.error} />
      {tests.data && <BuildTestRunView run={tests.data} onOpen={onOpen} />}
    </div>
  )
}
