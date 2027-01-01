import type { LineageGraphDoc, LineageNodeDoc } from '@dbdatakit/visuals'
import type { LineageBlock, LineageDefinition } from './api'

/** Nodes that are drawn as cards: every node that is not a column. */
export const isCard = (node: LineageNodeDoc) => node.kind !== 'column'

/** The cards a search finds: those whose name or id holds every word typed, case ignored, shortest name first. */
export function findCards(graph: LineageGraphDoc, text: string, limit = 12): LineageNodeDoc[] {
  const words = text.toLowerCase().split(/\s+/).filter((w) => w !== '')
  if (words.length === 0) return []
  return graph.nodes
    .filter(isCard)
    .filter((n) => words.every((w) => n.name.toLowerCase().includes(w) || n.id.toLowerCase().includes(w)))
    .sort((a, b) => a.name.length - b.name.length || a.id.localeCompare(b.id))
    .slice(0, limit)
}

/** The one card whose name is exactly the text (case ignored), if there is exactly one. */
export function exactCard(graph: LineageGraphDoc, text: string): LineageNodeDoc | undefined {
  const hits = graph.nodes.filter((n) => isCard(n) && n.name.toLowerCase() === text.trim().toLowerCase())
  return hits.length === 1 ? hits[0] : undefined
}

/** The sentence under a server's name in the list of what answered. */
export function serverNote(s: { nodes: number | null; edges: number | null; error: string | null; problems: string[] }): string {
  if (s.error) return `did not give its lineage: ${s.error}`
  const size = `${s.nodes ?? 0} nodes, ${s.edges ?? 0} edges`
  return s.problems.length > 0 ? `${size}; ${s.problems.length} left out` : size
}

/** The graph without the deployment nodes (packages, versions, channels, runners, their runs): those have their own screen, Deployments, and are not a flow of data. */
export function withoutDeployments<T extends LineageGraphDoc>(graph: T): T {
  const drop = new Set(graph.nodes.filter((n) => n.kind === 'deployment' || n.properties?.deployment !== undefined).map((n) => n.id))
  return { ...graph, nodes: graph.nodes.filter((n) => !drop.has(n.id)), edges: graph.edges.filter((e) => !drop.has(e.from) && !drop.has(e.to)) }
}

/** The status a node's checks give it (plan 23a FQ16), or null when it has none: `blocked`, `fail`, `error` or `pass`. */
export function checkStatusOf(node: LineageNodeDoc): 'blocked' | 'fail' | 'error' | 'pass' | null {
  const status = node.properties?.check_status
  return status === 'blocked' || status === 'fail' || status === 'error' || status === 'pass' ? status : null
}

/** The sentence about a node's checks: what they say, and for a block what it stops. Null when the node has no check. */
export function checkLine(node: LineageNodeDoc, blocks: LineageBlock[] | undefined): string | null {
  const status = checkStatusOf(node)
  if (status === null) return null
  const count = Number(node.properties?.check_count ?? 0)
  const failing = Number(node.properties?.check_failing ?? 0)
  const of = `${count} check${count === 1 ? '' : 's'}`
  if (status === 'pass') return `${of}, all passing`
  if (status === 'error') return `${of}, ${failing} could not run`
  if (status === 'fail') return `${of}, ${failing} failing (warn only: nothing is stopped)`
  const stops = blocks?.find((b) => b.node === node.id)?.stops ?? []
  const names = stops.map((s) => s.name)
  return `${of}, ${failing} failing, blocked by ${(node.properties?.check_blocking_ids ?? '').split(',').join(', ')}; ` +
    (stops.length === 0 ? 'nothing depends on it' : `stops ${stops.length}: ${names.slice(0, 5).join(', ')}${names.length > 5 ? ', ...' : ''}`)
}

/**
 * What the Gateway has counted of a table (plan 18 G08): how many statements read it, when the last one did and who. Null for a node that has no summary. The names of the readers come only to an administrator
 * (the Gateway sends `readers` to one and `reader_count` to everyone); what is counted is statements that name the table, found in their text, and never one record per query.
 */
export function usageLine(node: LineageNodeDoc): string | null {
  const reads = Number(node.properties?.reads ?? 0)
  if (!Number.isFinite(reads) || reads <= 0) return null
  const last = node.properties?.last_read ? ` · last ${node.properties.last_read.slice(0, 16).replace('T', ' ')} UTC` : ''
  const count = Number(node.properties?.reader_count ?? 0)
  const names = node.properties?.readers
  const who = names ? ` · read by ${names}` : count > 0 ? ` · ${count} reader${count === 1 ? '' : 's'}` : ''
  return `Read ${reads} time${reads === 1 ? '' : 's'}${last}${who}`
}

/** The definitions that read or write the node selected, or all of them when nothing is selected. */
export function definitionsFor(definitions: LineageDefinition[], selected: string | null): LineageDefinition[] {
  return selected ? definitions.filter((d) => selected in d.reads || selected in d.writes) : definitions
}

/** The deployment a definition runs in, from its id `dbdatakit://<deployment>/<kind>/<project>/<name>` (such as `main~prod`: the group and the channel). */
export function deploymentOf(definition: LineageDefinition): string {
  return /^dbdatakit:\/\/([^/]+)\//.exec(definition.id)?.[1] ?? ''
}

/** What is shown for a table or entity model a definition names: the name of its node in the graph, else the end of its id. */
export function tableLabel(graph: LineageGraphDoc, id: string): string {
  return graph.nodes.find((n) => n.id === id)?.name ?? id.slice(id.lastIndexOf('/') + 1)
}

/** The words about a definition's runs: the job they are recorded under and how often one is expected; empty when it says nothing. */
export function reportsLine(definition: LineageDefinition): string {
  const { job, expected_every: every } = definition.reports
  return [job ? `job ${job}` : '', every ? `expected every ${every}` : ''].filter((w) => w !== '').join(' · ')
}
