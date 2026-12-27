import { useState } from 'react'
import { useMutation, useQuery } from '@tanstack/react-query'
import { ErrorBanner } from '@dbdatakit/shell'
import { authoringReadApi, type FactsAnswer, type FactsRequest, type SourceSettings } from '../authoringReads'
import { CATALOG_CACHE_FILE } from '../catalogCache'
import { useDraftOrNull } from '../draft'
import { ChannelPicker, useChannelChoice } from './CatalogRefresh'

/** How often the screen asks how a read stands once the console stopped waiting. */
const FOLLOW_MS = 2000

/** What was read, in a line: `SQL Server 16.0 · database sales · change_tracking on, snapshot_isolation off`. */
export const settingsLine = (answer: FactsAnswer): string =>
  [[answer.product, answer.version].filter(Boolean).join(' '), answer.database ? `database ${answer.database}` : '', Object.entries(answer.settings ?? {}).map(([k, v]) => `${k} ${v}`).join(', ')]
    .filter(Boolean).join(' · ')

/**
 * **Read the settings** of a source connection: the server's version and the database settings the provisioning plan needs, read by the Runner's built-in task in the picked channel as the signed-in person. `onRead` hands them to the plan.
 * Design: docs/authoring-metadata.md#the-built-in-package-dbdatakit-metadata
 */
export function SourceSettingsRead({ project, connection, onRead }: { project: string; connection: string; onRead: (connection: string, settings: SourceSettings) => void }) {
  const draft = useDraftOrNull()
  const choice = useChannelChoice(project, connection, draft?.textOf(CATALOG_CACHE_FILE))
  const [asked, setAsked] = useState<FactsRequest | null>(null)
  const done = (answer: FactsAnswer) => {
    if (answer.state === 'done') onRead(connection, { database: answer.database ?? null, settings: answer.settings ?? {} })
    return answer
  }
  const start = useMutation<FactsAnswer, Error, FactsRequest>({ mutationFn: async (body) => done(await authoringReadApi.facts(choice.workspace!, project, body)), onMutate: setAsked })
  const running = start.data?.state === 'running' ? start.data : undefined
  const follow = useQuery({
    queryKey: ['console', 'source-settings', choice.workspace, project, running?.run_id], queryFn: async () => done(await authoringReadApi.followFacts(choice.workspace!, project, running!.run_id, asked!)),
    enabled: running !== undefined && asked !== null, refetchInterval: (q) => (q.state.data?.state === 'running' || q.state.data === undefined ? FOLLOW_MS : false), retry: false,
  })
  if (choice.workspace === null) return null
  const answer = start.data?.state === 'done' ? start.data : follow.data?.state === 'done' ? follow.data : undefined
  const waiting = start.isPending || (running !== undefined && answer === undefined && !follow.isError)
  return (
    <div style={{ marginTop: 6 }} data-testid="wsp-facts" data-connection={connection}>
      <ChannelPicker {...choice.picker} />
      <button type="button" className="btn btn-sm" style={{ marginTop: 6 }} disabled={choice.runner === '' || choice.channel === '' || waiting}
        onClick={() => start.mutate({ runner: choice.runner, channel: choice.channel, connection })} data-testid="wsp-facts-go">
        Read the settings of {connection}
      </button>
      {waiting && <div className="hint" data-testid="wsp-facts-waiting">Reading the settings of {connection}...</div>}
      <ErrorBanner error={start.error ?? follow.error} />
      {answer && <div className="hint" data-testid="wsp-facts-read">{settingsLine(answer)}</div>}
    </div>
  )
}
