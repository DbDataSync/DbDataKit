import { useState } from 'react'
import { compareInputs, compareProblem, EMPTY_COMPARE, MAX_SAMPLE_ROWS, type CompareAnswer, type CompareData, type CompareForm } from '../buildCompare'
import { useRunAnswer, RunAnswerStatus } from './AuthoringReads'
import { buildConnectionsOf } from './ProjectRunsPanel'

const shown = (v: string | null | undefined) => v ?? 'NULL'
const pairs = (o: Record<string, string | null>) => Object.entries(o).map(([k, v]) => `${k}=${shown(v)}`).join(', ')

/** A comparison's counts, columns, duplicate keys, differing columns, column statistics and, when values were asked for, sample rows. Drawn without a query so a test can render it. */
export function CompareResultView({ data }: { data: CompareData }) {
  const values = data.samples !== null
  const s = data.schema
  return (
    <div data-testid="wsp-compare-result" data-identical={String(data.identical)}>
      <div className={data.identical ? 'hint' : 'error'} data-testid="wsp-compare-verdict">{data.identical ? 'The tables are identical on the compared columns.' : 'The tables differ.'}</div>
      <div data-testid="wsp-compare-counts"><span className="mono">{data.left.table}</span>: {data.left.rows} rows, {data.left.columns} columns. <span className="mono">{data.right.table}</span>: {data.right.rows} rows, {data.right.columns} columns. Matched on {data.key.columns.join(', ')}.</div>
      <div data-testid="wsp-compare-columns">
        Compared {s.compared_columns.length} columns.
        {s.only_left.length > 0 && <div>Only in {data.left.table}: {s.only_left.join(', ')}</div>}
        {s.only_right.length > 0 && <div>Only in {data.right.table}: {s.only_right.join(', ')}</div>}
        {s.type_differences.map((t) => <div key={t.column}>Type differs: {t.column} is {t.left_type} and {t.right_type}</div>)}
        {s.not_compared.map((n) => <div key={n.column}>Not compared: {n.column} ({n.reason})</div>)}
      </div>
      {(data.duplicate_keys.left > 0 || data.duplicate_keys.right > 0) && <div className="warn" data-testid="wsp-compare-duplicates">Duplicated keys: {data.duplicate_keys.left} on the left, {data.duplicate_keys.right} on the right.</div>}
      {!data.rows.compared
        ? <div>Rows were not compared: the key is not unique. Choose columns that identify one row.</div>
        : data.rows.partial
          ? <div data-testid="wsp-compare-rows">The tables differ in {data.rows.partial.buckets_differing} of {data.rows.partial.buckets} buckets of the key. Columns that differ: {data.rows.partial.columns_differing.join(', ') || 'none'}.</div>
          : (
            <div data-testid="wsp-compare-rows">
              Matched rows: {data.rows.matched}. Only in {data.left.table}: {data.rows.only_left}. Only in {data.right.table}: {data.rows.only_right}. Matched rows whose values differ: {data.rows.differing}.
              {Object.entries(data.rows.differing_by_column).map(([column, n]) => <div key={column} data-testid="wsp-compare-differing" data-column={column}>{column}: {n}</div>)}
            </div>
          )}
      {data.column_stats.length > 0 && (
        <table className="table" data-testid="wsp-compare-stats">
          <thead><tr><th>Column</th><th>Not null, left</th><th>Not null, right</th>{values && <><th>Smallest and largest, left</th><th>Smallest and largest, right</th></>}</tr></thead>
          <tbody>{data.column_stats.map((c) => (
            <tr key={c.column}><td className="mono">{c.column}</td><td>{c.left_non_null}</td><td>{c.right_non_null}</td>
              {values && <><td className="mono">{shown(c.left_min)} .. {shown(c.left_max)}</td><td className="mono">{shown(c.right_min)} .. {shown(c.right_max)}</td></>}
            </tr>
          ))}</tbody>
        </table>
      )}
      {data.samples && (
        <div data-testid="wsp-compare-samples">
          {data.samples.only_left.length > 0 && <div>Only in {data.left.table}:{data.samples.only_left.map((r, i) => <div key={i} className="mono">{pairs(r.key)} | {pairs(r.values)}</div>)}</div>}
          {data.samples.only_right.length > 0 && <div>Only in {data.right.table}:{data.samples.only_right.map((r, i) => <div key={i} className="mono">{pairs(r.key)} | {pairs(r.values)}</div>)}</div>}
          {data.samples.differing.length > 0 && <div>Different values:{data.samples.differing.map((r, i) => <div key={i} className="mono">{pairs(r.key)}: {Object.entries(r.columns).map(([c, v]) => `${c} ${shown(v.left)} -> ${shown(v.right)}`).join('; ')}</div>)}</div>}
        </div>
      )}
    </div>
  )
}

/**
 * The **Compare** tab of a Build project: two tables of its connections compared by the Runner's `compare` task of the version the draft's newest deploy put on a Runner, with the read logins that channel binds.
 * Counts and types are recorded on the run; values are read only when **Show values** is ticked, shown here and kept nowhere.
 * Design: docs/authoring-metadata.md#rows-and-trials-are-answered-never-kept
 */
export function BuildComparePanel({ project, id, paths }: { project: string; id: string; paths: readonly string[] }) {
  const [form, setForm] = useState<CompareForm>(EMPTY_COMPARE)
  const run = useRunAnswer<CompareAnswer>(project, id)
  const connections = buildConnectionsOf(paths)
  const set = (patch: Partial<CompareForm>) => setForm((f) => ({ ...f, ...patch }))
  const problem = compareProblem(form)
  const data = run.answer?.document.data
  const failed = run.answer && !data ? [...(run.answer.document.errors ?? []), ...(run.answer.document.diagnostics ?? []).map((d) => `${d.code} ${d.message ?? d.found ?? ''}`)] : []
  const text = (name: keyof CompareForm, label: string, testId: string) => (
    <label className="stack" style={{ gap: 2 }}><span className="hint">{label}</span><input className="input mono" value={form[name] as string} onChange={(e) => set({ [name]: e.target.value })} data-testid={testId} /></label>
  )
  const select = (name: 'connection' | 'againstConnection', label: string, blank: string, testId: string) => (
    <label className="stack" style={{ gap: 2 }}><span className="hint">{label}</span>
      <select className="input" value={form[name]} onChange={(e) => set({ [name]: e.target.value })} data-testid={testId}><option value="">{blank}</option>{connections.map((c) => <option key={c} value={c}>{c}</option>)}</select>
    </label>
  )
  return (
    <div data-testid="wsp-build-compare">
      {!run.loading && run.version === null && <p className="hint" data-testid="wsp-compare-none">No build of this draft is published to a Runner yet: build it and publish it on the Builds tab, then compare here.</p>}
      <form className="row" style={{ gap: 8, flexWrap: 'wrap', alignItems: 'flex-end' }} onSubmit={(e) => { e.preventDefault(); if (!problem) run.ask({ task: 'compare', inputs: compareInputs(form) }) }}>
        {select('connection', 'Connection', 'Choose', 'wsp-compare-connection')}
        {text('table', 'Table (schema.table)', 'wsp-compare-table')}
        {text('against', 'With the table', 'wsp-compare-against')}
        {text('againstSchema', 'or the same name in schema', 'wsp-compare-against-schema')}
        {select('againstConnection', 'on connection', 'The same', 'wsp-compare-against-connection')}
        {text('key', 'Key columns (blank: the grain)', 'wsp-compare-key')}
        {text('columns', 'Only these columns', 'wsp-compare-only')}
        {text('excludeColumns', 'Leave out columns', 'wsp-compare-exclude')}
        <label className="row" style={{ gap: 4 }}><input type="checkbox" checked={form.showValues} onChange={(e) => set({ showValues: e.target.checked })} data-testid="wsp-compare-values" /> Show values</label>
        {form.showValues && <label className="stack" style={{ gap: 2 }}><span className="hint">Sample rows (up to {MAX_SAMPLE_ROWS})</span><input className="input" style={{ width: 80 }} placeholder="default" value={form.limit} onChange={(e) => set({ limit: e.target.value })} data-testid="wsp-compare-limit" /></label>}
        <button type="submit" className="btn btn-primary" disabled={problem !== null || run.version === null || run.pending || run.running !== undefined} title={problem ?? undefined} data-testid="wsp-compare-run">Compare</button>
      </form>
      {problem && <div className="hint" data-testid="wsp-compare-why">{problem}</div>}
      <RunAnswerStatus version={run.version} task="compare" warning={run.warning} pending={run.pending} running={run.running} error={run.error} testId="wsp-compare"
        productionNote={run.version ? `This compares tables of production (${run.version.channel} on ${run.version.targetName}) with the logins production binds. The run records the counts; values, when shown, are kept nowhere.` : undefined} />
      {run.run?.state === 'failed' && <div className="error" data-testid="wsp-compare-failed">{run.run.error}</div>}
      {failed.map((line, i) => <div key={i} className="error" data-testid="wsp-compare-error">{line}</div>)}
      {data && <CompareResultView data={data} />}
    </div>
  )
}
