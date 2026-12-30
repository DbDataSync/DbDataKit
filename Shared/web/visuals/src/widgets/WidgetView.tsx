import type { ReactNode } from 'react'
import { useTheme, type ThemeChoice } from '../theme'
import type { RenderedChart, RenderedMatrix } from '../types'
import type { Box, ParameterDefinition, ParameterValue, ParameterValues, WidgetDoc, WidgetOptionsDoc } from '../views/model'
import type { RenderedCustom, RenderedWidget } from '../views/rendered'
import { ChartWidget } from './ChartWidget'
import { CustomWidgetFrame } from '../custom/CustomWidgetFrame'
import { EmbedBlock } from './EmbedBlock'
import { ImageBlock } from './ImageBlock'
import { MatrixWidget } from './MatrixWidget'
import { MetricTile } from './MetricTile'
import { ControlWidget } from './ParameterControls'
import { TableWidget } from './TableWidget'
import { TextBlock } from './TextBlock'
import { EmptyTile, ErrorTile, LoadingTile } from './states'
import { bodyBox, densityClass, type DensityClass } from './density'
import { clickOf, drillOf, howOf, onSelectOf, selectedOf, parameterDefault, type Hit, type HitHow } from '../dashboard/interaction'

/** A click on a cell that names a link: the link's name, the widget and the cell's place in its result (a table's row; a matrix's row and column). */
export interface CellLink { name: string; widget: string; row: number; column?: number }

/** A row of a matrix that can expand was toggled (plan 32 DBR55): the widget, the row's index in the result, its typed `key` and whether it is to be expanded. */
export interface RowExpand { widget: string; row: number; key: Array<string | number | boolean | null>; expanded: boolean }

export interface WidgetViewProps {
  /** The widget's id in its document. */
  id: string
  widget: WidgetDoc
  /** What the client resolved for it; none while it loads. A text widget needs none. */
  result?: RenderedWidget
  loading?: boolean
  /** The tile's box in CSS pixels. Without one nothing is cut and a chart draws at the theme's size. */
  box?: Box
  theme?: ThemeChoice
  /** The layout's `widget_options` for this widget. */
  options?: WidgetOptionsDoc
  parameters?: ParameterValues
  definitions?: ParameterDefinition[]
  onParameterChange?: (parameter: string, value: ParameterValue) => void
  /** Whether the tile fills the whole container now (the widget scrolls), and the action that toggles it. */
  maximized?: boolean
  onMaximize?: () => void
  /** The widget was pointed at (plan 32 DBR08): a chart's mark, a table's row, a matrix's label or cell. Only a widget with an `on_select` or a `drill` can be; without a handler none is. */
  onHit?: (hit: Hit, how: HitHow) => void
  /** When the rows were read (hh:mm, as the host formats it) and whether the last refresh failed: shown small in the tile when given. */
  asOf?: string
  stale?: boolean
  /** Whether the host follows a `drill` (default yes): without it a widget with only a `drill` is not pointable. */
  canDrill?: boolean
  /** Whether the host follows an `on_click` link (default no): without it a widget with only an `on_click` is not pointable. */
  canFollow?: boolean
  /** Viewers sort a table or a matrix by clicking a header (plan 32 DBR45), on screen only; off by default so print, export and a host that does not say so are unchanged. */
  sortable?: boolean
  /** A table the server cut at its limit: the host runs it again with `order` (column field, direction; null, null for the document's order). */
  onServerSort?: (widget: string, field: string | null, dir: 'asc' | 'desc' | null) => void
  /** A cell that names a link of the document was clicked (an attribute's cell, plan 32 DBR51): the link's name and the cell's place in the result. The host decides what the link does; without it such a cell is plain text. */
  onLink?: (link: CellLink) => void
  /** Whether a table row has a staged change (plan 32 DBR53b): the widget's id and the row's values by field; a marked row is drawn so. */
  marked?: (widget: string, fields: Record<string, unknown>) => boolean
  /** A row that can expand was toggled (DBR55). The host reads its details (the server, as the viewer) and gives the matrix its `children` back; without a handler the toggle is not drawn. */
  onExpand?: (expand: RowExpand) => void
}

function isEmpty(result: RenderedWidget): boolean {
  switch (result.type) {
    case 'metric': return result.value === null || result.value === undefined
    case 'table': return result.rows.length === 0
    case 'matrix': return result.rows.length === 0
    case 'chart': return result.vega_lite.data.values.length === 0
    default: return false
  }
}

/**
 * One widget in its tile: a title bar (a metric carries its label instead), the body its type draws from its resolved result, and the three states besides drawn: **loading**, **empty** ("No data."), and
 * **error** (the server's code and words: one failing widget never fails the page). Light and dark by the theme; `density` is chosen from the box (a layout's `widget_options` can pin it).
 */
export function WidgetView({ id, widget, result, loading = false, box, theme = 'auto', options, parameters = {}, definitions = [], onParameterChange, maximized = false, onMaximize, onHit, asOf, stale = false, canDrill = true, canFollow = false, sortable = false, onServerSort, onLink, marked, onExpand }: WidgetViewProps) {
  const resolved = useTheme(theme)
  const density: DensityClass = box ? densityClass(widget.type, box, options?.density) : options?.density === 'compact' ? 's' : 'l'
  const titled = widget.title !== undefined && widget.type !== 'metric' && options?.show_title !== false
  const body = box ? bodyBox(box, titled) : undefined
  const maximizable = onMaximize !== undefined && titled && (widget.type === 'table' || widget.type === 'matrix' || widget.type === 'chart')
  const titleId = `vz-title-${id}`

  // pointing: only a widget that says what it does when selected or drilled is pointable
  const on = onSelectOf(widget)
  const pointable = onHit !== undefined && (on !== null || (canDrill && drillOf(widget) !== null) || (canFollow && clickOf(widget) !== null)) && (widget.type === 'chart' || widget.type === 'table' || widget.type === 'matrix')
  const chosen = selectedOf(widget, parameters)
  const clear = () => {
    if (!on) return
    const definition = definitions.find((d) => d.name === on.set)
    onParameterChange?.(on.set, definition ? parameterDefault(definition) : null)
  }
  const chip =
    on && chosen.length > 0 ? (
      <span className="vz-selection" data-testid={`vz-selection-${id}`}>
        <span>{`${definitions.find((d) => d.name === on.set)?.label ?? on.set}: ${chosen.join(', ')}`}</span>
        {onParameterChange ? <button type="button" className="vz-button" data-testid={`vz-selection-clear-${id}`} onClick={clear} aria-label={`Clear the selection of ${on.set}`}>Clear</button> : null}
      </span>
    ) : null

  const control = (value?: RenderedWidget) =>
    widget.type === 'control' ? <ControlWidget id={id} widget={widget} definition={definitions.find((d) => d.name === widget.parameter)} result={value as never} value={parameters[widget.parameter]} onChange={onParameterChange} /> : null

  let content: ReactNode
  if (result === undefined) {
    // text and a control draw from the document alone, so they have a body while the others wait
    if (widget.type === 'text') content = <TextBlock widget={widget} parameters={parameters} />
    else if (widget.type === 'control') content = control()
    else if (widget.type === 'external') content = <EmbedBlock widget={widget} />
    else if (widget.type === 'custom') content = loading ? <LoadingTile what={widget.title ?? widget.component} /> : <EmptyTile message={`Drawn by the app that owns it (${widget.component}).`} />
    else content = loading ? <LoadingTile what={widget.title} /> : <EmptyTile message="Nothing to show yet." />
  }
  else if (result.type === 'error') content = <ErrorTile code={result.code} message={result.message} path={result.path} suggestions={result.suggestions} />
  else if (result.type !== widget.type) content = <ErrorTile code="result_type_mismatch" message={`The ${widget.type} widget \`${id}\` was given the result of a ${result.type}.`} />
  else if (isEmpty(result)) content = <EmptyTile />
  else {
    switch (widget.type) {
      case 'metric': content = <MetricTile widget={widget} result={result as never} density={density} />; break
      case 'table': content = <TableWidget id={id} widget={widget} result={result as never} box={body} maximized={maximized} onMaximize={onMaximize} sortable={sortable} onServerSort={onServerSort ? (field, dir) => onServerSort(id, field, dir) : undefined} onLink={onLink ? (name, row) => onLink({ name, widget: id, row }) : undefined} onRow={pointable ? (index, m) => onHit!({ kind: 'row', index }, howOf(m)) : undefined} marked={marked ? (fields) => marked(id, fields) : undefined} />; break
      case 'matrix': content = <MatrixWidget view={result as RenderedMatrix} box={body} maximized={maximized} onMaximize={onMaximize} title={widget.title} sortable={sortable} onLink={onLink ? (name, row, column) => onLink({ name, widget: id, row, column }) : undefined} onExpand={onExpand ? (row, expanded) => { const k = (result as RenderedMatrix).rows[row]?.key; if (k) onExpand({ widget: id, row, key: k, expanded }) } : undefined} onCell={pointable ? (row, column, m) => onHit!({ kind: 'matrix', row, ...(column === undefined ? {} : { column }) }, howOf(m)) : undefined} />; break
      case 'chart': content = <ChartWidget view={result as RenderedChart} theme={resolved} box={body} density={density} options={options} onHit={pointable ? onHit : undefined} />; break
      case 'text': content = <TextBlock widget={widget} parameters={parameters} />; break
      case 'image': content = <ImageBlock widget={widget} result={result as never} />; break
      case 'control': content = control(result); break
      case 'external': content = <EmbedBlock widget={widget} result={result as never} />; break
      case 'custom': content = <CustomWidgetFrame id={id} widget={widget} result={result as RenderedCustom} box={body} />; break
    }
  }

  return (
    <section
      className={`vz vz-widget vz-w-${widget.type} vz-d-${density}${maximized ? ' vz-is-maximized' : ''}`}
      data-vz-theme={resolved}
      data-density={density}
      data-testid={`vz-widget-${id}`}
      aria-labelledby={titled ? titleId : undefined}
      aria-label={titled ? undefined : widget.type === 'metric' ? undefined : `${widget.type} ${id}`}
      aria-busy={result === undefined && loading ? true : undefined}
    >
      {titled ? (
        <header className="vz-widget-title">
          <h2 id={titleId}>{widget.title}</h2>
          {chip}
          {maximizable ? (
            <button type="button" className="vz-button" onClick={onMaximize} aria-pressed={maximized} aria-label={maximized ? `Close the full view of ${widget.title}` : `Maximize ${widget.title}`}>
              {maximized ? 'Close' : 'Maximize'}
            </button>
          ) : null}
        </header>
      ) : null}
      {titled ? null : chip}
      <div className="vz-widget-body">{content}</div>
      {asOf ? <span className={stale ? 'vz-asof vz-stale' : 'vz-asof'} data-testid={`vz-asof-${id}`}>{stale ? `as of ${asOf}, stale` : `as of ${asOf}`}</span> : null}
    </section>
  )
}
