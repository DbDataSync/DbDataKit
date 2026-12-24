import { PRODUCT, request } from '@dbdatakit/shell'
import type { InstanceSummary } from './api'

/** The products whose servers keep connections the console lists: a Gateway's data sources, each a `connection/1` file. */
export const CONNECTION_PRODUCTS = [PRODUCT.gateway] as const
export type ConnectionProduct = (typeof CONNECTION_PRODUCTS)[number]

export const keepsConnections = (server: InstanceSummary): boolean => server.reachable && (CONNECTION_PRODUCTS as readonly (string | null)[]).includes(server.product)

/** One connection of one server, as a line of the view across servers. */
export interface ConnectionRow {
  /** Unique among the rows: the server and the name. */
  key: string
  server: string
  serverName: string
  product: ConnectionProduct
  name: string
  /** What the connection is (plan 27a IX01): the servers listed here keep database connections; an API or a model provider is listed below, kept by the console. */
  kind: 'database'
  engine: string
  /** Where it connects, or how it may be used, in a few words. */
  detail: string
  /** False for a file the server cannot read. */
  valid: boolean
}

interface GatewayDataSource { name: string; engine: string | null; access: string | null; valid: boolean; managed_by: string | null }

const enc = encodeURIComponent
const relay = (server: InstanceSummary, path: string) => `/relay/${enc(server.id)}${path}`

/** A Gateway data source: its engine, whether it can write, and who manages it. */
export function gatewayConnectionRow(server: InstanceSummary, d: GatewayDataSource): ConnectionRow {
  const owner = d.managed_by ? `managed by ${d.managed_by}` : 'by hand'
  return {
    key: `${server.id}/${d.name}`, server: server.id, serverName: server.name, product: PRODUCT.gateway, name: d.name, kind: 'database', engine: d.engine ?? 'unreadable',
    detail: d.valid ? `${d.access ?? 'readwrite'}, ${owner}` : 'the file is not valid', valid: d.valid,
  }
}

/** By server, then by name, so a connection is where a person looks for it. */
export const sortConnections = (rows: ConnectionRow[]) => [...rows].sort((a, b) => a.serverName.localeCompare(b.serverName) || a.name.localeCompare(b.name))

/**
 * The data sources of every Gateway, each asked through the relay (as the monitoring view does). A Gateway that does not answer, or refuses the list, is named in `problems`, and the others still show.
 */
export async function loadConnections(servers: InstanceSummary[]): Promise<{ rows: ConnectionRow[]; problems: { server: string; message: string }[] }> {
  const rows: ConnectionRow[] = []
  const problems: { server: string; message: string }[] = []
  await Promise.all(servers.filter(keepsConnections).map(async (server) => {
    try {
      const { data_sources } = await request<{ data_sources: GatewayDataSource[] }>(relay(server, '/api/v1/data-sources'))
      rows.push(...data_sources.map((d) => gatewayConnectionRow(server, d)))
    } catch (error) {
      problems.push({ server: server.name, message: error instanceof Error ? error.message : 'No answer' })
    }
  }))
  return { rows: sortConnections(rows), problems }
}
