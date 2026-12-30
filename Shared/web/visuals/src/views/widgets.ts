import type { ValidateFunction } from 'ajv'
import {
  CHART_CHANNELS, COMPUTING, Issues, MARKS, NAME, VIEW, ajv, lazy, at, defs, isObject, isSafeTextLink, join, part, run,
} from './common'
import type { Json, ViewsIssue } from './common'
import { checkFormat } from './format'
import { UNKNOWN_GROUP, unknownGroup } from './groups'
import type { GroupDef } from './groups'
import { isLinkName, readLinkValues } from './links'
import type { LinkValue } from './links'
import coreSchema from '../../schemas/core.schema.json'

/**
 * The validator of the widget vocabulary (plan 32 section 2, DBR01): the shape check of a widgets map, as `ViewsLoader.LoadWidgets` does it in .NET. A widget is a type, its encodings and a query; the
 * Vega-Lite subset of a chart is closed and computes nothing; text is the safe markdown subset; an image is a raster held by hash; an explicit query must output every field the widget encodes.
 */

/** The parameters of a document a drill may lead to. */
export interface DrillTarget { name: string; required?: boolean; default?: unknown; type?: string; many?: boolean }

const WIDGET_TYPES = ['metric', 'chart', 'matrix', 'table', 'text', 'image', 'control', 'external', 'custom'] as const
const noProperties = (...names: string[]) => (copy: Json) => { for (const n of names) (copy.properties as Json)[n] = {} }
const widgetChecks: Record<string, ValidateFunction> = {
  metric: part(defs.widget_metric!, noProperties('query')),
  chart: part(defs.widget_chart!, noProperties('query', 'mark', 'encodings')),
  matrix: part(defs.widget_matrix!, noProperties('query')),
  table: part(defs.widget_table!, noProperties('query')),
  text: part(defs.widget_text!),
  image: part(defs.widget_image!),
  control: part(defs.widget_control!),
  external: part(defs.widget_external!),
  custom: part(defs.widget_custom!, noProperties('params', 'links')),
}
const queryChecks: Record<string, ValidateFunction> = {
  derived: part(defs.query_derived!), semantic: part(defs.query_explicit_semantic!), saved: part(defs.query_explicit_saved!), store: part(defs.query_explicit_store!), ref: part(defs.query_explicit_ref!),
}
const channelCheck = lazy(() => ajv.getSchema(`${(coreSchema as { $id: string }).$id}#/$defs/chart_channel`)!)
const levelsCheck = lazy(() => ajv.getSchema(`${(coreSchema as { $id: string }).$id}#/$defs/x_levels`)!)

export const RAW_HTML = /<[A-Za-z/!?]/
export const MARKDOWN_IMAGE = /!\[[^\]]*\]\([^)]*\)/
export const MARKDOWN_LINK = /\[[^\]]*\]\(([^)]*)\)/g
export const PARAM_USE = /\{\{\s*params\.([A-Za-z0-9_-]+)\s*\}\}/g

export interface WidgetInfo { id: string; type: string; raw: Json }

/** What reading widgets needs of the rest of the document. */
export interface Context {
  kind?: 'dashboard' | 'report'; declared: Set<string>; targets?: Record<string, DrillTarget[]>; widgetIds: Set<string> | null
  /** The `params` of the widget being read, which the markers in the filters of its encoded measures are mapped through. */
  queryParams?: Json
  /** The groups the document declares, by name (plan 32 DBR52); undefined when widgets are read alone with none, which skips the check of a group's name. */
  groups?: Record<string, GroupDef>
  /** The links the widgets name (`on_click`), collected for the document to resolve once it has read `links`. */
  clickRefs?: { name: string; path: string }[]
}

/**
 * The shape check of a widgets map alone: the same checks a document runs on its `widgets`, for a map an assistant's answer, a portal block or a pin holds. `parameters` are the names the widgets may use.
 * What needs the catalog (an encoded field the model lacks) is the engine's to say at publish.
 */
export function validateWidgets(widgets: unknown, parameters: string[] = [], base = 'widgets', targets?: Record<string, DrillTarget[]>, groups?: Record<string, GroupDef>): ViewsIssue[] {
  const issues = new Issues()
  checkWidgets(widgets, { declared: new Set(parameters), widgetIds: null, targets, groups }, issues, base)
  return issues.list
}

// ---- widgets ----

export function checkWidgets(raw: unknown, context: Context, issues: Issues, base = 'widgets'): WidgetInfo[] | null {
  if (!isObject(raw)) { issues.add('DBD-106', base, '`widgets` must be a mapping.'); return null }
  const entries = Object.entries(raw)
  if (entries.length === 0) { issues.add('DBD-106', base, '`widgets` defines at least one widget.'); return null }
  if (entries.length > 100) { issues.add('DBD-106', base, 'A document has at most 100 widgets.'); return null }
  const list: WidgetInfo[] = []
  for (const [id, widget] of entries) {
    if (!NAME.test(id)) { issues.add('DBD-106', join(base, id), `\`${id}\` is not a widget id.`); continue }
    const info = checkWidget(id, widget, join(base, id), context, issues)
    if (info) list.push(info)
  }
  return list
}

/** An encoded field; `alias` and `filtered` are those of its object form (DBR50): the output of the field is its alias. */
interface Encoded { channel: string; field: string; path: string; alias?: string; filtered?: boolean }
const outputOf = (f: Encoded) => f.alias ?? f.field

/** Whether a widget's encodings name a group anywhere (`{group: name}`). */
const usesGroup = (node: unknown): boolean =>
  Array.isArray(node) ? node.some(usesGroup) : isObject(node) ? Object.entries(node).some(([k, v]) => (k === 'group' && typeof v === 'string') || (k !== 'query' && usesGroup(v))) : false

const DISPLAYS = ['text', 'icon', 'badge']
const MANY = ['mixed', 'first', 'last', 'count', 'list']

/**
 * How an attribute shows in a cell (plan 32 section 9h, DBR51), as `ViewsLoader.AttributeOptions` reads it: `display`, `icons` (an icon display needs its map and a map needs the icon display), `many` (a matrix entry
 * only) and `link`, a named link of the document, resolved once the document has read `links`. The shape (the closed icon vocabulary, the keys) is the schema's.
 */
function attributeOptions(entry: Json, path: string, matrix: boolean, context: Context, issues: Issues): void {
  const display = typeof entry.display === 'string' && DISPLAYS.includes(entry.display) ? entry.display : undefined
  if (isObject(entry.icons)) {
    if (display !== undefined && display !== 'icon') issues.add('DBD-106', join(path, 'icons'), '`icons` belong to `display: icon`.')
  } else if (display === 'icon' && entry.icons === undefined) issues.add('DBD-106', join(path, 'display'), '`display: icon` needs `icons`: the icon each value shows.')
  if (entry.many !== undefined && !matrix) issues.add('DBD-106', join(path, 'many'), '`many` is for an attribute entry of a matrix: a table row has one value.')
  else if (entry.many !== undefined && !(typeof entry.many === 'string' && MANY.includes(entry.many))) issues.add('DBD-106', join(path, 'many'), `\`many\` is one of: ${MANY.join(', ')}.`)
  if (isLinkName(entry.link)) context.clickRefs?.push({ name: entry.link, path: join(path, 'link') })
}

/** What the object form of a measure says beyond the field (plan 32 DBR50): the `alias` that names its output, whether it has `filters`; the markers in them are checked as the query's are. */
function measureOptions(entry: Json, path: string, field: Encoded, context: Context, issues: Issues): Encoded {
  const alias = typeof entry.alias === 'string' && /^[a-z][a-z0-9_]{0,63}$/.test(entry.alias) ? entry.alias : undefined
  const filtered = Array.isArray(entry.filters) && entry.filters.length > 0
  if (filtered) markers(entry.filters, join(path, 'filters'), context.queryParams, context, issues)
  return { ...field, alias, filtered }
}


function checkWidget(id: string, raw: unknown, path: string, context: Context, issues: Issues): WidgetInfo | null {
  if (!isObject(raw)) { issues.add('DBD-106', path, `The widget \`${id}\` must be a mapping.`); return null }
  const type = raw.type
  if (type === undefined) { issues.add('DBD-105', join(path, 'type'), 'Required key `type` is missing.'); return null }
  if (typeof type !== 'string' || !(WIDGET_TYPES as readonly string[]).includes(type)) { issues.add('DBD-107', join(path, 'type'), `\`${String(type)}\` is not a widget type.`); return null }

  run(widgetChecks[type]!, raw, { kind: 'widget', type }, path, issues)
  formats(raw, type, path, issues)
  const fields: Encoded[] = []
  context.queryParams = isObject(raw.query) && isObject(raw.query.params) ? raw.query.params : undefined
  const encodings = isObject(raw.encodings) ? raw.encodings : undefined
  const ep = join(path, 'encodings')
  switch (type) {
    case 'metric':
      for (const channel of ['value', 'compare'] as const) {
        const v = encodings?.[channel]
        if (typeof v === 'string') fields.push({ channel, field: v, path: join(ep, channel) })
        else if (isObject(v) && typeof v.field === 'string') fields.push(measureOptions(v, join(ep, channel), { channel, field: v.field, path: join(join(ep, channel), 'field') }, context, issues))
      }
      break
    case 'chart': chart(raw, path, fields, context, issues); break
    case 'matrix':
      if (raw.expanded !== undefined) expanded(raw, join(path, 'expanded'), issues)
      {
        // a row that expands (`show: drill`, DBR55) is made of the rows' plain fields, and the columns have no group either
        const rows = encodings?.rows
        const columns = encodings?.columns
        const isGroup = (e: unknown): boolean => isObject(e) && e.group !== undefined
        if (Array.isArray(rows)) {
          const at0 = rows.findIndex((e) => isGroup(e) && (e as Json).show === 'drill')
          if (at0 >= 0 && rows.some((e, i) => isGroup(e) && i !== at0)) issues.add('DBD-106', join(at(join(ep, 'rows'), at0), 'show'), "A row that expands (`show: drill`) is made of the rows' plain fields: the rows have no other group.")
          else if (at0 >= 0 && Array.isArray(columns) && columns.some(isGroup)) issues.add('DBD-106', join(at(join(ep, 'rows'), at0), 'show'), 'A matrix with a row that expands (`show: drill`) has plain fields on its columns: no group.')
        }
      }
      for (const axis of ['rows', 'columns'] as const) {
        const list = encodings?.[axis]
        if (Array.isArray(list)) list.forEach((f, i) => {
          if (typeof f === 'string') fields.push({ channel: axis, field: f, path: at(join(ep, axis), i) })
          else if (isObject(f) && f.group !== undefined) {
            // a field group on an axis (DBR52): the same combined field, or `{group, show: always}` the details of each row
            const gp = at(join(ep, axis), i)
            for (const key of Object.keys(f)) if (!['group', 'show'].includes(key)) issues.add('DBD-104', join(gp, key), `Unknown key \`${key}\` in a group entry of the ${axis}.`)
            if (typeof f.group === 'string' && NAME.test(f.group) && context.groups !== undefined && context.groups[f.group] === undefined) issues.add(UNKNOWN_GROUP, join(gp, 'group'), unknownGroup(f.group, context.groups))
            if (f.show !== undefined && axis !== 'rows') issues.add('DBD-106', join(gp, 'show'), "A group's details go with the rows: `show` is for an entry of `rows`.")
          } else if (isObject(f) && f.show !== undefined) issues.add('DBD-106', join(at(join(ep, axis), i), 'show'), '`show` belongs to a group entry (`group:`).')
          else if (isObject(f) && typeof f.field === 'string') fields.push({ channel: axis, field: f.field, path: join(at(join(ep, axis), i), 'field') })
        })
        if (Array.isArray(list)) {
          // one level of an axis carries a sort: it is the sort of the axis (the second is the one refused, as the .NET loader does)
          const sorted = list.map((f, i) => (isObject(f) && f.sort !== undefined ? i : -1)).filter((i) => i >= 0)
          if (sorted.length > 1) issues.add('DBD-106', join(at(join(ep, axis), sorted[1]!), 'sort'), `Only one level of the ${axis} carries a sort: it is the sort of the axis.`)
        }
      }
      if (Array.isArray(encodings?.values)) encodings.values.forEach((v, i) => {
        if (!isObject(v)) return
        const vp = at(join(ep, 'values'), i)
        if (v.attribute !== undefined) {
          // an attribute in the cell area (DBR51): shown at the cells' grain, by the one-row rule
          if (v.field !== undefined) issues.add('DBD-106', join(vp, 'field'), 'A value is a measure (`field`) or an attribute (`attribute`), not both.')
          else if (typeof v.attribute === 'string' && v.attribute.length > 0) {
            fields.push({ channel: 'values', field: v.attribute, path: join(vp, 'attribute') })
            attributeOptions(v, vp, true, context, issues)
            for (const bad of ['alias', 'filters']) if (v[bad] !== undefined) issues.add('DBD-106', join(vp, bad), `\`${bad}\` belongs to a measure: an attribute has no aggregate to narrow or name.`)
            if (encodings?.values_on === 'rows') issues.add('DBD-106', join(ep, 'values_on'), 'A matrix with an attribute among its values lists the values across the columns: `values_on: rows` is not available.')
          }
        } else if (typeof v.field === 'string') {
          for (const bad of ['display', 'icons', 'many', 'link']) if (v[bad] !== undefined) issues.add('DBD-106', join(vp, bad), `\`${bad}\` belongs to an attribute entry (\`attribute:\`); this value is a measure.`)
          fields.push(measureOptions(v, vp, { channel: 'values', field: v.field, path: join(vp, 'field') }, context, issues))
        }
      })
      break
    case 'table':
      if (Array.isArray(encodings?.columns)) encodings.columns.forEach((c, i) => {
        if (!isObject(c) || typeof c.field !== 'string') return
        const cp = at(join(ep, 'columns'), i)
        fields.push(measureOptions(c, cp, { channel: 'columns', field: c.field, path: join(cp, 'field') }, context, issues))
        attributeOptions(c, cp, false, context, issues)
      })
      break
    case 'text': text(raw, path, context, issues); break
    case 'external': external(raw, path, context, issues); break
    case 'custom': custom(raw, path, context, issues); break
    case 'control':
      if (typeof raw.parameter === 'string' && NAME.test(raw.parameter) && !context.declared.has(raw.parameter))
        issues.add(VIEW('008'), join(path, 'parameter'), `The control edits \`${raw.parameter}\`, a parameter the document does not declare.`)
      break
  }
  if (type === 'metric' || type === 'chart' || type === 'matrix' || type === 'table') {
    if (raw.query === undefined) issues.add('DBD-105', join(path, 'query'), 'Required key `query` is missing.')
    else {
      const query = checkQuery(raw.query, join(path, 'query'), context, issues)
      if (query.explicit && query.outputs)
        for (const f of fields.filter((f) => !query.outputs!.has(outputOf(f))))
          issues.add(VIEW('005'), f.path, `\`${outputOf(f)}\` is encoded as ${f.channel} but is not an output of the query (it gives ${[...query.outputs].sort().join(', ')}).`)
      // a written query says its own measures: the filters of an encoded measure are how a derived request is told, so there they have no meaning
      // an attribute in a matrix's cells needs the request asked at the cells' grain, which only a derived query does
      if (query.explicit && type === 'matrix')
        for (const f of fields.filter((f) => f.channel === 'values' && f.path.endsWith('.attribute')))
          issues.add(VIEW('007'), f.path, `\`${f.field}\` is an attribute among the values of a matrix, which asks for the request at the cells' grain, but the query is written out (\`mode: explicit\`).`)
      if (query.explicit && usesGroup(raw))
        issues.add(VIEW('007'), join(path, 'encodings'), 'A field group asks for its levels as attributes, but the query is written out (`mode: explicit`).')
      if (query.explicit)
        for (const f of fields.filter((f) => f.filtered))
          issues.add(VIEW('007'), f.path, `\`${f.field}\` carries \`filters\`, but the query is written out (\`mode: explicit\`) and says its own measures.`)
    }
    if (raw.on_select !== undefined) onSelect(raw.on_select, join(path, 'on_select'), context, issues)
    if (raw.drill !== undefined) drill(raw.drill, join(path, 'drill'), context, issues)
    if (raw.on_click !== undefined && type !== 'metric' && isLinkName(raw.on_click)) {
      if (raw.drill !== undefined) issues.add('DBD-106', join(path, 'on_click'), 'A widget follows `on_click` (a link of the document) or `drill` (the same thing written in place), not both.')
      else context.clickRefs?.push({ name: raw.on_click, path: join(path, 'on_click') })
    }
  }
  return { id, type, raw }
}

/** A custom widget (DBR30): the values of its parameters (a literal or a declared parameter, never a field of a clicked row) and the links it may open, by name, resolved once the document has read `links`. */
function custom(raw: Json, path: string, context: Context, issues: Issues): void {
  if (raw.params !== undefined) {
    const given: Record<string, LinkValue> = {}
    readLinkValues(raw.params, join(path, 'params'), context, issues, given)
    for (const [name, v] of Object.entries(given))
      if (v.kind === 'field') issues.add('DBD-106', join(join(path, 'params'), name), 'A row field is not a value here: a custom widget is not clicked, so give `$params.name` or a literal.')
  }
  if (raw.links !== undefined) {
    const lp = join(path, 'links')
    if (!Array.isArray(raw.links)) issues.add('DBD-106', lp, '`links` must be a list.')
    else if (raw.links.length > 50) issues.add('DBD-106', lp, '`links` has at most 50 entries.')
    else raw.links.forEach((n, i) => {
      if (!isLinkName(n)) issues.add('DBD-106', at(lp, i), 'A link of a widget is a name: lower-case letters, digits, hyphen and underscore, starting with a letter (at most 64).')
      else if ((raw.links as unknown[]).slice(0, i).includes(n)) issues.add(VIEW('020'), at(lp, i), `The link ${n} is listed twice.`)
      else context.clickRefs?.push({ name: n, path: at(lp, i) })
    })
  }
}

/** The formats a widget names: a metric's, a table column's, a matrix value's and axis level's, a chart channel's; the words are `ViewFormat.Check`'s in .NET. */
function formats(raw: Json, type: string, path: string, issues: Issues): void {
  const one = (format: unknown, where: string) => {
    if (format === undefined) return
    const problem = checkFormat(format)
    if (!problem) return
    issues.add('DBD-106', problem.key !== '' && isObject(format) ? join(where, problem.key) : where, problem.message)
  }
  const ep = join(path, 'encodings')
  const encodings = isObject(raw.encodings) ? raw.encodings : undefined
  if (type === 'metric') {
    one(raw.format, join(path, 'format'))
    for (const channel of ['value', 'compare'] as const) { const v = encodings?.[channel]; if (isObject(v)) one(v.format, join(join(ep, channel), 'format')) }
  }
  const columns = encodings?.columns
  if (type === 'table' && Array.isArray(columns))
    columns.forEach((c, i) => { if (isObject(c)) one(c.format, join(at(join(ep, 'columns'), i), 'format')) })
  if (type === 'matrix') {
    if (Array.isArray(encodings?.values)) encodings.values.forEach((v, i) => { if (isObject(v)) one(v.format, join(at(join(ep, 'values'), i), 'format')) })
    for (const axis of ['rows', 'columns'] as const) {
      const list = encodings?.[axis]
      if (Array.isArray(list)) list.forEach((f, i) => { if (isObject(f)) one(f.format, join(at(join(ep, axis), i), 'format')) })
    }
  }
  if (type === 'chart' && encodings)
    for (const [channel, value] of Object.entries(encodings)) {
      const items = (channel === 'tooltip' || channel === 'y') && Array.isArray(value) ? value.map((v, i) => [v, at(join(ep, channel), i)] as const) : ([[value, join(ep, channel)]] as const)
      for (const [item, where] of items) if (isObject(item)) one(item.format, join(where, 'format'))
      if (channel === 'x' && Array.isArray(value)) value.forEach((level, i) => { if (isObject(level)) one(level.format, join(at(join(ep, 'x'), i), 'format')) })
    }
}

/** A chart's mark and encodings: the Vega-Lite subset, closed. Anything that fetches or computes is refused by name (no computation in the chart spec). */
function chart(raw: Json, path: string, fields: Encoded[], context: Context, issues: Issues): void {
  const computing = (p: string, key: string) => issues.add(VIEW('004'), p, `\`${key}\` isn't allowed in a chart: it fetches data or computes a value; computation belongs in the widget's query.`)
  const mark = raw.mark
  const mp = join(path, 'mark')
  if (isObject(mark)) {
    for (const key of Object.keys(mark)) {
      if (COMPUTING.includes(key)) computing(join(mp, key), key)
      else if (!['type', 'tooltip', 'point'].includes(key)) issues.add('DBD-104', join(mp, key), `Unknown key \`${key}\` in a mark.`)
    }
    if (mark.type === undefined) issues.add('DBD-105', join(mp, 'type'), 'Required key `type` is missing.')
    else if (typeof mark.type !== 'string' || !MARKS.includes(mark.type)) issues.add(VIEW('004'), join(mp, 'type'), `A mark's type is one of: ${MARKS.join(', ')}.`)
    for (const k of ['tooltip', 'point']) if (k in mark && typeof mark[k] !== 'boolean') issues.add('DBD-106', join(mp, k), `\`${k}\` is true or false.`)
  } else if (mark !== undefined && !(typeof mark === 'string' && MARKS.includes(mark))) issues.add(VIEW('004'), mp, `\`mark\` is one of: ${MARKS.join(', ')}.`)

  const encodings = raw.encodings
  const ep = join(path, 'encodings')
  if (encodings === undefined) return
  if (!isObject(encodings)) { issues.add('DBD-106', ep, '`encodings` must be a mapping.'); return }
  for (const [channel, value] of Object.entries(encodings)) {
    const cp = join(ep, channel)
    if (!CHART_CHANNELS.includes(channel)) {
      if (COMPUTING.includes(channel)) computing(cp, channel)
      else issues.add('DBD-104', cp, `Unknown key \`${channel}\` in the encodings of a chart.`)
      continue
    }
    if (channel === 'x' && Array.isArray(value)) { nestedAxis(value, cp, mark, encodings, join(ep, 'column'), fields, issues); continue }
    const items: [unknown, string][] = (channel === 'tooltip' || channel === 'y') && Array.isArray(value) ? value.map((v, i) => [v, at(cp, i)]) : [[value, cp]]
    if (channel === 'y' && Array.isArray(value) && (value.length === 0 || value.length > 8)) issues.add('DBD-106', cp, 'A `y` list names 1 to 8 measures.')
    if (channel === 'y' && Array.isArray(value) && value.length > 1 && encodings.color !== undefined)
      issues.add('DBD-106', join(ep, 'color'), 'A chart with several measures on `y` has no `color`: the series are the colors.')
    for (const [item, p] of items) {
      if (typeof item === 'string' && item.length > 0) fields.push({ channel, field: item, path: p })
      else if (isObject(item) && item.group !== undefined) {
        run(channelCheck, item, { kind: 'channel' }, p, issues)
        groupChannel(channel, item, p, context, issues)
      } else if (isObject(item)) {
        run(channelCheck, item, { kind: 'channel' }, p, issues)
        if (typeof item.field === 'string' && item.field.length > 0) fields.push(measureOptions(item, p, { channel, field: item.field, path: join(p, 'field') }, context, issues))
      } else issues.add('DBD-106', p, 'A channel is a field name, or a mapping with `field`, `type`, `sort`, `stack` and `title`.')
    }
  }
}

/**
 * A matrix's `expanded` (plan 32 DBR55): the rows the document shows expanded, each the member values of the row's own fields, outermost first; it needs a rows entry `{group, show: drill}` (as `ViewsLoader.Expanded` reads it).
 */
function expanded(raw: Json, path: string, issues: Issues): void {
  const list = raw.expanded
  if (!Array.isArray(list)) return
  const rows = isObject(raw.encodings) && Array.isArray(raw.encodings.rows) ? raw.encodings.rows : []
  const isGroup = (e: unknown): boolean => isObject(e) && e.group !== undefined
  if (!rows.some((e) => isGroup(e) && (e as Json).show === 'drill')) { issues.add('DBD-106', path, '`expanded` names rows of a matrix whose `rows` have an entry with `show: drill`.'); return }
  const own = rows.filter((e) => !isGroup(e)).length
  list.forEach((key, i) => {
    if (!Array.isArray(key)) return
    if (key.length !== own) issues.add('DBD-106', at(path, i), `An expanded row names a value for each of the rows' fields (${own}); this one names ${key.length}.`)
  })
}

/** A chart channel that is a field group (`{group: name}` with a `title` and a `sort`, plan 32 DBR52): one field made of the group's levels; as `ViewsLoader.GroupChannel` reads it. */
function groupChannel(channel: string, item: Json, p: string, context: Context, issues: Issues): void {
  if (channel === 'y' || channel === 'tooltip') issues.add('DBD-106', join(p, 'group'), `A group is a set of attributes: it goes in \`x\`, \`color\`, \`column\` or \`row\`, not \`${channel}\`.`)
  if (item.field !== undefined) issues.add('DBD-106', join(p, 'field'), 'A channel is a field or a group, not both.')
  for (const bad of ['format', 'alias', 'filters', 'type', 'stack']) if (item[bad] !== undefined) issues.add('DBD-106', join(p, bad), `\`${bad}\` is not for a group: the group's own \`template\` and the levels' formats say how it reads.`)
  if (item.sort !== undefined && !(typeof item.sort === 'string' && ['ascending', 'descending', 'sort_key'].includes(item.sort))) issues.add('DBD-106', join(p, 'sort'), "A group's `sort` is ascending, descending or sort_key: the levels give the order.")
  if (typeof item.group === 'string' && NAME.test(item.group) && context.groups !== undefined && context.groups[item.group] === undefined) issues.add(UNKNOWN_GROUP, join(p, 'group'), unknownGroup(item.group, context.groups))
}

/**
 * A chart's `x` as a list, outermost level first (plan 32 DBR42), as `ViewsLoader.NestedAxis` reads it: one to three levels, each a field name or `{field, format, sort, title}`; a line or an area mark and a
 * `column` channel are refused (a line breaks between the groups; the nested axis is drawn with the facet).
 */
function nestedAxis(levels: unknown[], path: string, mark: unknown, encodings: Json, columnPath: string, fields: Encoded[], issues: Issues): void {
  run(levelsCheck, levels, { kind: 'channel' }, path, issues)
  const markType = isObject(mark) ? mark.type : mark
  if (levels.length > 1 && (markType === 'line' || markType === 'area'))
    issues.add('DBD-106', path, `A ${String(markType)} chart has no nested axis: a line breaks between the groups.`)
  if (levels.length > 1 && encodings.column !== undefined)
    issues.add('DBD-106', columnPath, 'A chart with a nested `x` has no `column`: the nested axis is drawn with the facet.')
  levels.forEach((level, i) => {
    const p = at(path, i)
    if (typeof level === 'string' && level.length > 0) fields.push({ channel: 'x', field: level, path: p })
    else if (isObject(level) && typeof level.field === 'string' && level.field.length > 0) fields.push({ channel: 'x', field: level.field, path: join(p, 'field') })
  })
}

/**
 * An `external` widget (plan 32 DBR19), as `ViewsLoader.ExternalBody` reads it: dashboards only (a report is paged and exported, a frame is neither), an https address, and `with` values that are literals or
 * `$params.name` of a declared parameter.
 */
function external(raw: Json, path: string, context: Context, issues: Issues): void {
  if (context.kind === 'report') issues.add(VIEW('038'), join(path, 'type'), 'A report has no `external` widget: a report is paged and exported, and a frame is neither.')
  if (isObject(raw.with))
    for (const [name, value] of Object.entries(raw.with))
      if (typeof value === 'string' && value.startsWith('$params.') && !context.declared.has(value.slice(8)))
        issues.add(VIEW('008'), join(join(path, 'with'), name), `\`${value}\` names a parameter the document does not declare.`)
}

function text(raw: Json, path: string, context: Context, issues: Issues): void {
  if (typeof raw.text !== 'string' || raw.text.length === 0) return
  const tp = join(path, 'text')
  for (const line of raw.text.split('\n')) {
    if (RAW_HTML.test(line)) issues.add(VIEW('002'), tp, 'Text has no HTML or script: this looks like a tag.')
    if (MARKDOWN_IMAGE.test(line)) issues.add(VIEW('002'), tp, 'Text carries no image: use an `image` widget, which holds the picture by hash.')
    for (const m of line.matchAll(MARKDOWN_LINK)) {
      const index = m.index ?? 0
      if (index > 0 && line[index - 1] === '!') continue
      if (!isSafeTextLink(m[1]!)) issues.add(VIEW('002'), tp, `\`${m[1]}\` is not a link text may carry: only a path on the host that starts with a single \`/\`.`)
    }
    for (const m of line.matchAll(PARAM_USE)) if (!context.declared.has(m[1]!)) issues.add(VIEW('008'), tp, `\`{{params.${m[1]}}}\` names a parameter the document does not declare.`)
  }
}

function onSelect(raw: unknown, path: string, context: Context, issues: Issues): void {
  if (!isObject(raw)) { issues.add('DBD-106', path, '`on_select` must be a mapping.'); return }
  for (const key of Object.keys(raw)) if (!['set', 'from'].includes(key)) issues.add('DBD-104', join(path, key), `Unknown key \`${key}\` in \`on_select\`.`)
  for (const key of ['set', 'from']) if (raw[key] === undefined) issues.add('DBD-105', join(path, key), `Required key \`${key}\` is missing.`)
  if (typeof raw.set === 'string' && NAME.test(raw.set) && !context.declared.has(raw.set)) issues.add(VIEW('008'), join(path, 'set'), `Selecting sets \`${raw.set}\`, a parameter the document does not declare.`)
  else if (raw.set !== undefined && !(typeof raw.set === 'string' && NAME.test(raw.set))) issues.add('DBD-106', join(path, 'set'), '`set` is a name.')
}

function drill(raw: unknown, path: string, context: Context, issues: Issues): void {
  if (!isObject(raw)) { issues.add('DBD-106', path, '`drill` must be a mapping.'); return }
  for (const key of Object.keys(raw)) if (!['to', 'with'].includes(key)) issues.add('DBD-104', join(path, key), `Unknown key \`${key}\` in \`drill\`.`)
  let target: string | undefined
  let targetKind: string | undefined
  if (raw.to === undefined) issues.add('DBD-105', join(path, 'to'), 'Required key `to` is missing.')
  else if (!isObject(raw.to)) issues.add('DBD-106', join(path, 'to'), '`to` must be a mapping.')
  else {
    const tp = join(path, 'to')
    for (const key of Object.keys(raw.to)) if (!['dashboard', 'report', 'view'].includes(key)) issues.add('DBD-104', join(tp, key), `Unknown key \`${key}\` in \`to\`.`)
    const keys = Object.keys(raw.to)
    if (keys.length !== 1) issues.add('DBD-106', tp, '`to` names exactly one of `dashboard`, `report` or `view`.')
    else if (['dashboard', 'report', 'view'].includes(keys[0]!)) {
      const v = raw.to[keys[0]!]
      if (typeof v === 'string' && NAME.test(v)) { target = v; targetKind = keys[0] } else issues.add('DBD-106', join(tp, keys[0]!), 'A drill target is a name.')
    }
  }
  const given = new Set<string>()
  if (raw.with !== undefined) {
    if (!isObject(raw.with)) issues.add('DBD-106', join(path, 'with'), '`with` must be a mapping.')
    else for (const [name, value] of Object.entries(raw.with)) {
      const wp = join(join(path, 'with'), name)
      if (!NAME.test(name)) issues.add('DBD-106', wp, 'A parameter name is lower-case letters, digits, \'-\' and \'_\'.')
      given.add(name)
      if (typeof value !== 'string') { issues.add('DBD-106', wp, 'A value is `$field` of the clicked row, `$params.name`, or a literal.'); continue }
      if (value.startsWith('$params.') && !context.declared.has(value.slice(8))) issues.add(VIEW('008'), wp, `\`${value}\` names a parameter the document does not declare.`)
    }
  }
  const theirs = target && context.targets?.[`${targetKind}:${target}`]
  if (theirs) for (const p of theirs.filter((p) => p.required === true && p.default === undefined && !given.has(p.name)))
    issues.add(VIEW('037'), path, `The drill to ${targetKind} \`${target}\` does not give its required parameter \`${p.name}\`.`)
}

// ---- queries ----

interface QueryInfo { explicit: boolean; outputs: Set<string> | null }

function checkQuery(raw: unknown, path: string, context: Context, issues: Issues): QueryInfo {
  const none: QueryInfo = { explicit: false, outputs: null }
  if (!isObject(raw)) { issues.add('DBD-106', path, '`query` must be a mapping.'); return none }
  const forms = ['semantic', 'saved', 'store', 'ref'].filter((k) => raw[k] !== undefined)
  const mode = raw.mode
  const modeOk = mode === undefined || mode === 'derived' || mode === 'explicit'
  if (!modeOk) issues.add(VIEW('007'), join(path, 'mode'), '`mode` is one of: derived, explicit.')
  if (forms.length > 1) { issues.add(VIEW('007'), path, `A query is one form: ${forms.join(', ')} are written together.`); return none }
  if (forms.length === 0) {
    if (mode === 'explicit') { issues.add(VIEW('007'), join(path, 'mode'), '`mode: explicit` needs the query itself: `semantic`, `saved`, `store` or `ref`.'); return none }
    run(queryChecks.derived!, raw, { kind: 'query' }, path, issues)
    paramMap(raw.params, path, context, issues)
    markers(raw, path, isObject(raw.params) ? raw.params : undefined, context, issues)
    return none
  }
  if (mode !== 'explicit') { issues.add(VIEW('007'), mode === undefined ? path : join(path, 'mode'), `A written query says \`mode: explicit\` (the query has \`${forms[0]}\`).`); return none }
  const form = forms[0]!
  run(queryChecks[form]!, raw, { kind: 'query' }, path, issues)
  const outputs = (value: unknown): Set<string> | null => (Array.isArray(value) && value.length > 0 && value.every((v) => typeof v === 'string' && v.length > 0) ? new Set(value as string[]) : null)
  let found: Set<string> | null = null
  if (form === 'semantic' && isObject(raw.semantic)) {
    const hasRequest = raw.semantic.request !== undefined
    const hasSql = raw.semantic.sql !== undefined
    if (hasRequest === hasSql) issues.add(VIEW('007'), join(path, 'semantic'), '`semantic` has exactly one of `request` (a semantic request) and `sql` (semantic SQL).')
    else if (isObject(raw.semantic.request)) {
      found = new Set<string>()
      for (const key of ['measures', 'attributes'] as const) {
        const entries = raw.semantic.request[key]
        if (Array.isArray(entries)) for (const e of entries) {
          if (typeof e === 'string') found.add(e)
          else if (isObject(e)) { const name = e.as ?? e.measure; if (typeof name === 'string') found.add(name) }
        }
      }
    }
  } else if (form === 'saved' || form === 'ref') found = outputs(raw.outputs)
  else if (form === 'store' && isObject(raw.store)) found = outputs(raw.store.columns)
  paramMap(raw.params, path, context, issues)
  markers(raw, path, isObject(raw.params) ? raw.params : undefined, context, issues)
  return { explicit: true, outputs: found }
}

/** The document parameter each entry of a query's `params` names must be declared. */
function paramMap(raw: unknown, path: string, context: Context, issues: Issues): void {
  if (!isObject(raw)) return
  for (const [name, value] of Object.entries(raw))
    if (typeof value === 'string' && NAME.test(value) && !context.declared.has(value)) issues.add(VIEW('008'), join(join(path, 'params'), name), `\`${value}\` is not a parameter of the document.`)
}

function markers(node: unknown, path: string, map: Json | undefined, context: Context, issues: Issues): void {
  if (Array.isArray(node)) node.forEach((n, i) => markers(n, at(path, i), map, context, issues))
  else if (isObject(node)) {
    const keys = Object.keys(node)
    if (keys.length === 1 && keys[0] === 'param' && typeof node.param === 'string') {
      if (!context.declared.has(node.param) && map?.[node.param] === undefined) issues.add(VIEW('008'), join(path, 'param'), `\`{param: ${node.param}}\` names a parameter the document does not declare.`)
    } else for (const [k, v] of Object.entries(node)) markers(v, join(path, k), map, context, issues)
  }
}

