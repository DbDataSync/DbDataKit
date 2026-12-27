import { useState } from 'react'
import { Field, parseYaml, renameKey, setAt, type FormOverride, type NodeProps } from '@dbdatakit/shell'
import { NameBox, TextArea, YamlArea, record, textOf } from '../forms'

/** A query's name, and a parameter's, as the semantic format writes them. */
const QUERY_NAME = /^[a-z][a-z0-9_]*$/
const PARAMETER_TYPES = ['string', 'integer', 'number', 'boolean']

export interface QueriesContext {
  /** The whole file, for the changes that move more than one value (a rename, a pasted entry). */
  text: string
  onText: (text: string) => void
}

/** What a semantic file offers a query to name: its attributes (`dimension.attribute`), the first measure and the model's name. */
export function membersOf(text: string): { attributes: string[]; measure: string | null; model: string | null } {
  const root = record(parseYaml(text).value)
  const attributes = Object.entries(record(root.dimensions)).flatMap(([dimension, d]) => Object.keys(record(record(d).attributes)).map((a) => `${dimension}.${a}`))
  return { attributes, measure: Object.keys(record(root.measures))[0] ?? null, model: typeof root.name === 'string' ? root.name : null }
}

/** The semantic SQL a new query starts with: the file's first measure of its model, which the check accepts. */
export function newQueryOf(text: string): { sql: string } {
  const { measure, model } = membersOf(text)
  return { sql: measure && model ? `SELECT MEASURE(${measure}) FROM ${model}` : 'SELECT' }
}

/**
 * The entries of a pasted `queries:` mapping (the Gateway's **Promote to the model** text), or a mapping of names to entries, added to the file: one that would replace a query already there, or has no `sql` or `request`, is refused by
 * name and nothing is added.
 */
export function pasteQueries(text: string, pasted: string): { text: string; added: string[] } | { problem: string } {
  const parsed = parseYaml(pasted)
  if (parsed.errors.length > 0) return { problem: `The pasted text is not YAML: ${parsed.errors[0]}` }
  const root = record(parsed.value)
  const entries = Object.entries('queries' in root ? record(root.queries) : root)
  if (entries.length === 0) return { problem: 'Paste the text that starts with `queries:`.' }
  const taken = record(record(parseYaml(text).value).queries)
  for (const [name, entry] of entries) {
    if (!QUERY_NAME.test(name)) return { problem: `'${name}' is not a query name: lower-case letters, digits and "_", starting with a letter.` }
    if (name in taken) return { problem: `This file already has a query '${name}'. Rename it or the pasted one.` }
    if (!('sql' in record(entry)) && !('request' in record(entry))) return { problem: `'${name}' has neither \`sql\` nor \`request\`.` }
  }
  return { text: entries.reduce((t, [name, entry]) => setAt(t, ['queries', name], entry), text), added: entries.map(([name]) => name) }
}

/** The default of a parameter as typed: a number or a truth for those types, a list in `[...]` brackets, and the words as they are otherwise. */
function defaultValue(typed: string, type: string | undefined): unknown {
  if (type === 'string' && !typed.startsWith('[')) return typed
  const parsed = parseYaml(typed)
  return parsed.errors.length === 0 && parsed.value !== undefined ? parsed.value : typed
}

function Parameter({ at, name, value, props, context, attributes }: { at: (string | number)[]; name: string; value: Record<string, unknown>; props: NodeProps; context: QueriesContext; attributes: string }) {
  const id = `wsp-param-${at[1]}-${name}`
  const path = [...at, 'parameters', name]
  const check = (key: string, on: boolean) => (on ? props.set([...path, key], true) : props.remove([...path, key]))
  return (
    <div className="row" style={{ gap: 8, flexWrap: 'wrap', alignItems: 'center' }} data-testid={id}>
      <NameBox name={name} label={`Parameter ${name}`} testId={`${id}-name`} onRename={(to) => context.onText(renameKey(context.text, [...at, 'parameters'], name, to))} />
      <input className="input mono" list={attributes} placeholder="for: dimension.attribute" aria-label={`Attribute of ${name}`} value={textOf(value.for)} data-testid={`${id}-for`} onChange={(e) => (e.target.value === '' ? props.remove([...path, 'for']) : props.set([...path, 'for'], e.target.value))} />
      <select className="input" aria-label={`Type of ${name}`} value={textOf(value.type)} data-testid={`${id}-type`} onChange={(e) => (e.target.value === '' ? props.remove([...path, 'type']) : props.set([...path, 'type'], e.target.value))}>
        <option value="">type from the attribute</option>
        {PARAMETER_TYPES.map((t) => <option key={t} value={t}>{t}</option>)}
      </select>
      <label className="row" style={{ gap: 4 }}><input type="checkbox" checked={value.many === true} data-testid={`${id}-many`} onChange={(e) => check('many', e.target.checked)} /> list</label>
      <label className="row" style={{ gap: 4 }}><input type="checkbox" checked={value.required === true} data-testid={`${id}-required`} onChange={(e) => check('required', e.target.checked)} /> required</label>
      <label className="row" style={{ gap: 4 }} title="A list with no values matches no rows."><input type="checkbox" checked={value.empty === 'matches_none'} data-testid={`${id}-empty`} onChange={(e) => (e.target.checked ? props.set([...path, 'empty'], 'matches_none') : props.remove([...path, 'empty']))} /> empty matches none</label>
      <input className="input mono" placeholder="default" aria-label={`Default of ${name}`} value={'default' in value ? (typeof value.default === 'object' ? JSON.stringify(value.default) : textOf(value.default)) : ''} data-testid={`${id}-default`} onChange={(e) => (e.target.value === '' ? props.remove([...path, 'default']) : props.set([...path, 'default'], defaultValue(e.target.value, value.type as string | undefined)))} />
      <button type="button" className="btn btn-sm" data-testid={`${id}-remove`} onClick={() => props.remove(path)}>Remove</button>
    </div>
  )
}

function Query({ name, value, props, context, attributes }: { name: string; value: Record<string, unknown>; props: NodeProps; context: QueriesContext; attributes: string }) {
  const at = ['queries', name]
  const asRequest = 'request' in value
  const parameters = record(value.parameters)
  const [parameter, setParameter] = useState('')
  const id = `wsp-query-${name}`
  return (
    <fieldset className="card" style={{ padding: 10, margin: 0, display: 'grid', gap: 8 }} data-testid={id}>
      <legend className="hint mono" style={{ padding: '0 6px' }}>{name}</legend>
      <div className="row" style={{ gap: 8, flexWrap: 'wrap', alignItems: 'center' }}>
        <NameBox name={name} label={`Name of ${name}`} testId={`${id}-name`} onRename={(to) => { if (QUERY_NAME.test(to)) context.onText(renameKey(context.text, ['queries'], name, to)) }} />
        <input className="input" style={{ flex: 1, minWidth: 160 }} placeholder="what it answers" aria-label={`Description of ${name}`} value={textOf(value.description)} data-testid={`${id}-description`} onChange={(e) => (e.target.value === '' ? props.remove([...at, 'description']) : props.set([...at, 'description'], e.target.value))} />
        <select className="input" aria-label={`Form of ${name}`} value={asRequest ? 'request' : 'sql'} data-testid={`${id}-kind`}
          onChange={(e) => {
            const { sql: _sql, request: _request, ...rest } = value
            props.set(at, e.target.value === 'request' ? { ...rest, request: { spec_version: '0.3', kind: 'query', query: {} } } : { ...rest, ...newQueryOf(context.text) })
          }}>
          <option value="sql">semantic SQL</option>
          <option value="request">request</option>
        </select>
        <button type="button" className="btn btn-sm" data-testid={`${id}-remove`} onClick={() => props.remove(at)}>Remove query</button>
      </div>
      {asRequest
        ? <YamlArea label="request" testId={`${id}-request`} value={value.request} onValue={(v) => props.set([...at, 'request'], v)} hint="A semantic request of kind query; {param: name} stands for a parameter." />
        : <TextArea label="sql" testId={`${id}-sql`} value={textOf(value.sql)} onText={(t) => props.set([...at, 'sql'], t)} hint="Semantic SQL on this model; its markers (:name) are the query's parameters." />}
      <div style={{ display: 'grid', gap: 6 }} data-testid={`${id}-parameters`}>
        {Object.entries(parameters).map(([p, v]) => <Parameter key={p} at={at} name={p} value={record(v)} props={props} context={context} attributes={attributes} />)}
        <div className="row" style={{ gap: 6 }}>
          <input className="input sm mono" placeholder="parameter name" aria-label={`New parameter of ${name}`} value={parameter} data-testid={`${id}-newparam`} onChange={(e) => setParameter(e.target.value)} />
          <button type="button" className="btn btn-sm" disabled={parameter === '' || parameter in parameters} data-testid={`${id}-addparam`} onClick={() => { props.set([...at, 'parameters', parameter], {}); setParameter('') }}>Add parameter</button>
        </div>
      </div>
    </fieldset>
  )
}

function Queries({ props, context }: { props: NodeProps; context: QueriesContext }) {
  const queries = record(props.value)
  const { attributes } = membersOf(context.text)
  const [name, setName] = useState('')
  const [pasted, setPasted] = useState('')
  const [problem, setProblem] = useState<string | null>(null)
  const list = 'wsp-query-attributes'
  const why = name === '' ? null : !QUERY_NAME.test(name) ? 'A query name is lower-case letters, digits and "_", starting with a letter.' : name in queries ? `There is a query '${name}' already.` : null
  return (
    <fieldset className="card" style={{ padding: 10, margin: 0, display: 'grid', gap: 10 }} data-testid="wsp-queries">
      <legend className="hint" style={{ padding: '0 6px' }}>queries: named queries the model offers as views and functions</legend>
      <datalist id={list}>{attributes.map((a) => <option key={a} value={a} />)}</datalist>
      {Object.entries(queries).map(([q, v]) => <Query key={q} name={q} value={record(v)} props={props} context={context} attributes={list} />)}
      <div className="row" style={{ gap: 6, flexWrap: 'wrap' }}>
        <input className="input sm mono" placeholder="revenue_by_region" aria-label="New query name" value={name} data-testid="wsp-query-new-name" onChange={(e) => setName(e.target.value)} />
        <button type="button" className="btn btn-sm" disabled={name === '' || why !== null} data-testid="wsp-query-new" onClick={() => { props.set(['queries', name], newQueryOf(context.text)); setName('') }}>New query</button>
        {why && <span className="hint" data-testid="wsp-query-new-why">{why}</span>}
      </div>
      <Field label="Paste from a Gateway (Promote to the model)">
        <textarea className="input mono" rows={3} spellCheck={false} value={pasted} data-testid="wsp-query-paste" onChange={(e) => { setPasted(e.target.value); setProblem(null) }} />
      </Field>
      <div className="row" style={{ gap: 6 }}>
        <button type="button" className="btn btn-sm" disabled={pasted.trim() === ''} data-testid="wsp-query-paste-add"
          onClick={() => {
            const done = pasteQueries(context.text, pasted)
            if ('problem' in done) { setProblem(done.problem); return }
            context.onText(done.text)
            setPasted('')
          }}>Add pasted queries</button>
        {problem && <span className="hint warn" data-testid="wsp-query-paste-why">{problem}</span>}
      </div>
    </fieldset>
  )
}

/** The `queries:` of a semantic file, one card a query. */
export function savedQueriesOverride(context: QueriesContext): FormOverride {
  return { match: (c) => c.path.length === 1 && c.path[0] === 'queries', render: (props) => <Queries key="queries" props={props} context={context} /> }
}
