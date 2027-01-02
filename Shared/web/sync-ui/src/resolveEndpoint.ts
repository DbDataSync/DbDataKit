import type { ConnectionView, EndpointRef, ResolvedRef, TableSpec } from './types'

/** The database a table of the connection is in, as its file names it; '' when the file names none. */
export const databaseOf = (connections: readonly ConnectionView[], name: string): string => connections.find((c) => c.name === name)?.database ?? ''

/**
 * The endpoint a mapping side uses once the replication's is applied, as Sync resolves it (`EndpointResolution`): the connection is the mapping's own
 * or the replication's, and the database is that connection's.
 */
export function resolveSide(inherited: EndpointRef | null, spec: TableSpec, connections: readonly ConnectionView[]): ResolvedRef {
  const connectionName = spec.connectionName ?? inherited?.connectionName ?? ''
  return { connectionName, database: databaseOf(connections, connectionName), schema: spec.schema, table: spec.table }
}
