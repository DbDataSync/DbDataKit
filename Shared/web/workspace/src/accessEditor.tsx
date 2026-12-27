// The editor of a definition's `access:` section (access/1: row rules over rules tables, column rules), one for a semantic file and a Store model. The check of the draft is the authority on what a rule means and says where it is wrong.
import { useState } from 'react'
import { Field, parseYaml, renameKey, type FormOverride, type NodeProps } from '@dbdatakit/shell'
import { listOf, record, textOf, NameBox } from './forms'

/** What the definition offers a rule to name: its datasets, the columns of each, and the rules tables it can suggest. */
export interface AccessTargets {
  datasets: string[]
  columns: (dataset: string) => string[]
  rulesTables: string[]
}

export interface AccessContext {
  /** The whole file, for renaming a key of a rule's column mapping in place. */
  text: string
  onText: (text: string) => void
  /** What the access section may name, read from the file. */
  targets: AccessTargets
  /** How a rules table is written here, for the box's hint. */
  tableHint: string
}

/** A semantic file's targets: the models its bindings and measures name, and the columns they name of each. */
export function semanticTargets(text: string): AccessTargets {
  const root = record(parseYaml(text).value)
  const columns = new Map<string, Set<string>>()
  const note = (table: unknown, column: unknown) => {
    if (typeof table !== 'string') return
    const set = columns.get(table) ?? new Set<string>()
    if (typeof column === 'string') set.add(column)
    columns.set(table, set)
  }
  for (const d of Object.values(record(root.dimensions)))
    for (const a of Object.values(record(record(d).attributes)))
      for (const b of Object.values(record(record(a).bindings))) note(record(b).table, record(b).column)
  for (const m of Object.values(record(root.measures))) note(record(record(m).of).table, record(record(m).of).column)
  const datasets = [...columns.keys()]
  return { datasets, columns: (dataset) => [...(columns.get(dataset) ?? [])], rulesTables: datasets }
}

/** A Store model's targets: its entities and their attributes. A rules table is `schema.table` of the model's connection that a Build model produces, so the model names none. */
export function storeTargets(text: string): AccessTargets {
  const entities = record(record(parseYaml(text).value).entities)
  return { datasets: Object.keys(entities), columns: (dataset) => Object.keys(record(record(entities[dataset]).attributes)), rulesTables: [] }
}

type Path = (string | number)[]
const SUBJECT_KINDS = ['group', 'person']

/** The first `name1`, `name2`, ... no id in the section uses: rule and group ids are unique in a definition. */
export function nextId(access: unknown, prefix: 'group' | 'rule'): string {
  const groups = listOf(record(access).row).flatMap((r) => listOf(record(r).groups))
  const used = new Set((prefix === 'group' ? groups : groups.flatMap((g) => listOf(record(g).rules))).map((x) => record(x).id))
  let n = 1
  while (used.has(`${prefix}${n}`)) n++
  return `${prefix}${n}`
}

function Text({ label, value, onText, testId, list, placeholder }: { label: string; value: unknown; onText: (t: string) => void; testId: string; list?: string; placeholder?: string }) {
  return <Field label={label}><input className="input mono" list={list} placeholder={placeholder} value={textOf(value)} data-testid={testId} onChange={(e) => onText(e.target.value)} /></Field>
}

function Choice({ label, value, options, onValue, testId, unset }: { label: string; value: unknown; options: readonly string[]; onValue: (v: string) => void; testId: string; unset?: string }) {
  return (
    <Field label={label}>
      <select className="input" value={value === null ? 'null' : textOf(value)} data-testid={testId} onChange={(e) => onValue(e.target.value)}>
        {unset !== undefined && <option value="">{unset}</option>}
        {options.map((o) => <option key={o} value={o}>{o}</option>)}
      </select>
    </Field>
  )
}

const setOrRemove = (props: NodeProps, path: Path, value: string) => (value === '' ? props.remove(path) : props.set(path, value))

/** The pairs of a rule's `columns`: the dataset's column, matched with the rules table's. */
function Pairs({ path, value, props, context, columns, id }: { path: Path; value: Record<string, unknown>; props: NodeProps; context: AccessContext; columns: string; id: string }) {
  const [name, setName] = useState('')
  return (
    <div style={{ display: 'grid', gap: 6 }} data-testid={`${id}-columns`}>
      <span className="hint">columns: the dataset's column = the rules table's column</span>
      {Object.entries(value).map(([column, rules]) => (
        <div key={column} className="row" style={{ gap: 6 }}>
          <NameBox name={column} label={`Dataset column ${column}`} testId={`${id}-pair-${column}-name`} onRename={(to) => context.onText(renameKey(context.text, path, column, to))} />
          <span>=</span>
          <input className="input mono" aria-label={`Rules column for ${column}`} value={textOf(rules)} data-testid={`${id}-pair-${column}`} onChange={(e) => props.set([...path, column], e.target.value)} />
          <button type="button" className="btn btn-sm" aria-label={`Remove ${column}`} data-testid={`${id}-pair-${column}-remove`} onClick={() => props.remove([...path, column])}>Remove</button>
        </div>
      ))}
      <div className="row" style={{ gap: 6 }}>
        <input className="input sm mono" list={columns} placeholder="dataset column" aria-label="New matched column" value={name} data-testid={`${id}-newpair`} onChange={(e) => setName(e.target.value)} />
        <button type="button" className="btn btn-sm" disabled={name === '' || name in value} data-testid={`${id}-addpair`} onClick={() => { props.set([...path, name], name); setName('') }}>Match column</button>
      </div>
    </div>
  )
}

function Rule({ path, value, props, context, id, columns, tables }: { path: Path; value: Record<string, unknown>; props: NodeProps; context: AccessContext; id: string; columns: string; tables: string }) {
  return (
    <fieldset className="card" style={{ padding: 8, margin: 0, display: 'grid', gap: 8 }} data-testid={id}>
      <legend className="hint mono" style={{ padding: '0 6px' }}>rule {textOf(value.id)}</legend>
      <div className="row" style={{ gap: 8, flexWrap: 'wrap', alignItems: 'flex-end' }}>
        <Text label="id" value={value.id} testId={`${id}-id`} onText={(t) => props.set([...path, 'id'], t)} />
        <Choice label="effect" value={value.effect} options={['include', 'exclude']} testId={`${id}-effect`} onValue={(v) => props.set([...path, 'effect'], v)} />
        <Text label="rules table" value={value.table} list={tables} placeholder={context.tableHint} testId={`${id}-table`} onText={(t) => props.set([...path, 'table'], t)} />
        <Text label="subject column" value={value.subject} testId={`${id}-subject`} onText={(t) => props.set([...path, 'subject'], t)} />
        <Choice label="subject kind" value={value.subject_kind} unset="group (default)" options={SUBJECT_KINDS} testId={`${id}-subject-kind`} onValue={(v) => setOrRemove(props, [...path, 'subject_kind'], v)} />
        <Text label="max age" value={value.max_age} placeholder="1h" testId={`${id}-max-age`} onText={(t) => setOrRemove(props, [...path, 'max_age'], t)} />
      </div>
      <Pairs path={[...path, 'columns']} value={record(value.columns)} props={props} context={context} columns={columns} id={id} />
      <div><button type="button" className="btn btn-sm" data-testid={`${id}-remove`} onClick={() => props.remove(path)}>Remove rule</button></div>
    </fieldset>
  )
}

const newRule = (access: unknown) => ({ id: nextId(access, 'rule'), effect: 'include', table: '', subject: '', columns: {} })

function Dataset({ at, value, props, context, lists }: { at: number; value: Record<string, unknown>; props: NodeProps; context: AccessContext; lists: { datasets: string; tables: string } }) {
  const path: Path = ['access', 'row', at]
  const id = `wsp-access-row-${at}`
  const columns = `${id}-columns-list`
  const groups = listOf(value.groups)
  return (
    <fieldset className="card" style={{ padding: 10, margin: 0, display: 'grid', gap: 8 }} data-testid={id}>
      <legend className="hint mono" style={{ padding: '0 6px' }}>rows of {textOf(value.dataset) || '...'}</legend>
      <datalist id={columns}>{context.targets.columns(textOf(value.dataset)).map((c) => <option key={c} value={c} />)}</datalist>
      <div className="row" style={{ gap: 8, flexWrap: 'wrap', alignItems: 'flex-end' }}>
        <Text label="dataset" value={value.dataset} list={lists.datasets} testId={`${id}-dataset`} onText={(t) => props.set([...path, 'dataset'], t)} />
        <Choice label="groups combine" value={value.match} unset="all (default)" options={['all', 'any']} testId={`${id}-match`} onValue={(v) => setOrRemove(props, [...path, 'match'], v)} />
        <button type="button" className="btn btn-sm" data-testid={`${id}-remove`} onClick={() => props.remove(path)}>Remove dataset</button>
      </div>
      {groups.map((g, gi) => {
        const group = record(g)
        const gpath: Path = [...path, 'groups', gi]
        const gid = `${id}-group-${gi}`
        const rules = listOf(group.rules)
        return (
          <fieldset key={gi} className="card" style={{ padding: 8, margin: 0, display: 'grid', gap: 8 }} data-testid={gid}>
            <legend className="hint mono" style={{ padding: '0 6px' }}>group {textOf(group.id)}</legend>
            <div className="row" style={{ gap: 8, flexWrap: 'wrap', alignItems: 'flex-end' }}>
              <Text label="id" value={group.id} testId={`${gid}-id`} onText={(t) => props.set([...gpath, 'id'], t)} />
              <Choice label="include rules combine" value={group.match} unset="all (default)" options={['all', 'any']} testId={`${gid}-match`} onValue={(v) => setOrRemove(props, [...gpath, 'match'], v)} />
              <button type="button" className="btn btn-sm" data-testid={`${gid}-remove`} onClick={() => props.remove(gpath)}>Remove group</button>
            </div>
            {rules.map((r, ri) => <Rule key={ri} path={[...gpath, 'rules', ri]} value={record(r)} props={props} context={context} id={`${gid}-rule-${ri}`} columns={columns} tables={lists.tables} />)}
            <div><button type="button" className="btn btn-sm" data-testid={`${gid}-addrule`} onClick={() => props.set([...gpath, 'rules', rules.length], newRule(props.value))}>Add rule</button></div>
          </fieldset>
        )
      })}
      <div><button type="button" className="btn btn-sm" data-testid={`${id}-addgroup`} onClick={() => props.set([...path, 'groups', groups.length], { id: nextId(props.value, 'group'), rules: [newRule(props.value)] })}>Add group</button></div>
    </fieldset>
  )
}

function ColumnRuleRow({ at, value, props, context, datasets }: { at: number; value: Record<string, unknown>; props: NodeProps; context: AccessContext; datasets: string }) {
  const path: Path = ['access', 'columns', at]
  const id = `wsp-access-column-${at}`
  const columns = `${id}-columns-list`
  // the reader takes `treatment: null` as the word
  const treatment = value.treatment === null ? 'null' : textOf(value.treatment)
  return (
    <div className="row" style={{ gap: 8, flexWrap: 'wrap', alignItems: 'flex-end' }} data-testid={id}>
      <datalist id={columns}>{context.targets.columns(textOf(value.dataset)).map((c) => <option key={c} value={c} />)}</datalist>
      <Text label="person or group" value={value.subject} testId={`${id}-subject`} onText={(t) => props.set([...path, 'subject'], t)} />
      <Choice label="subject kind" value={value.subject_kind} unset="group (default)" options={SUBJECT_KINDS} testId={`${id}-subject-kind`} onValue={(v) => setOrRemove(props, [...path, 'subject_kind'], v)} />
      <Text label="dataset" value={value.dataset} list={datasets} testId={`${id}-dataset`} onText={(t) => props.set([...path, 'dataset'], t)} />
      <Text label="column" value={value.column} list={columns} testId={`${id}-column`} onText={(t) => props.set([...path, 'column'], t)} />
      <Choice label="treatment" value={treatment} options={['hide', 'mask', 'null']} testId={`${id}-treatment`} onValue={(v) => {
        if (v !== 'mask' && value.mask !== undefined) { const { mask: _mask, ...rest } = value; props.set(path, { ...rest, treatment: v }) } else props.set([...path, 'treatment'], v)
      }} />
      {treatment === 'mask' && <Choice label="mask" value={value.mask} unset="fixed (default)" options={['fixed', 'hash']} testId={`${id}-mask`} onValue={(v) => setOrRemove(props, [...path, 'mask'], v)} />}
      <button type="button" className="btn btn-sm" data-testid={`${id}-remove`} onClick={() => props.remove(path)}>Remove</button>
    </div>
  )
}

function Access({ props, context }: { props: NodeProps; context: AccessContext }) {
  const access = record(props.value)
  const rows = listOf(access.row)
  const columnRules = listOf(access.columns)
  const lists = { datasets: 'wsp-access-datasets', tables: 'wsp-access-tables' }
  return (
    <fieldset className="card" style={{ padding: 10, margin: 0, display: 'grid', gap: 10 }} data-testid="wsp-access">
      <legend className="hint" style={{ padding: '0 6px' }}>access: who sees which rows and columns</legend>
      <datalist id={lists.datasets}>{context.targets.datasets.map((d) => <option key={d} value={d} />)}</datalist>
      <datalist id={lists.tables}>{context.targets.rulesTables.map((d) => <option key={d} value={d} />)}</datalist>
      <Text label="max age of a rules table" value={access.max_age} placeholder="1h" testId="wsp-access-max-age" onText={(t) => setOrRemove(props, ['access', 'max_age'], t)} />
      <div style={{ display: 'grid', gap: 8 }}>
        <span className="hint">Row rules</span>
        {rows.map((r, i) => <Dataset key={i} at={i} value={record(r)} props={props} context={context} lists={lists} />)}
        <div><button type="button" className="btn btn-sm" data-testid="wsp-access-addrow" onClick={() => props.set(['access', 'row', rows.length], { dataset: context.targets.datasets[0] ?? '', groups: [{ id: nextId(access, 'group'), rules: [newRule(access)] }] })}>Add row rules</button></div>
      </div>
      <div style={{ display: 'grid', gap: 8 }}>
        <span className="hint">Column rules</span>
        {columnRules.map((c, i) => <ColumnRuleRow key={i} at={i} value={record(c)} props={props} context={context} datasets={lists.datasets} />)}
        <div><button type="button" className="btn btn-sm" data-testid="wsp-access-addcolumn" onClick={() => props.set(['access', 'columns', columnRules.length], { subject: '', dataset: context.targets.datasets[0] ?? '', column: '', treatment: 'hide' })}>Add column rule</button></div>
      </div>
    </fieldset>
  )
}

/** The `access:` section of a definition's file. */
export function accessOverride(context: AccessContext): FormOverride {
  return { match: (c) => c.path.length === 1 && c.path[0] === 'access', render: (props) => <Access key="access" props={props} context={context} /> }
}
