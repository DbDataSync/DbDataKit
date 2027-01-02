import { useQuery } from '@tanstack/react-query'
import { workspaceApi } from '../api'
import { replicationMappingsOf, replicationOf, writeReplication } from '../build/replicationMappings'
import { useDraft } from '../draft'

/**
 * **Replication mapping** of a mapped model: the mappings of the Sync projects of the draft's workspace (from `workspace.yaml` and their files), one of which the model may name as the mapping that writes its table.
 * Choosing one writes `replication:` and takes out the columns, grain, indexes, foreign keys and name the mapping now gives, as an unsaved edit of the file; the check of the draft reads the mapping's columns.
 * Design: DbDataBuild/docs/models.md#reading-the-table-a-replication-mapping-writes
 */
export function BuildReplicationMapping({ text, onText, readOnly }: { text: string; onText: (text: string) => void; readOnly: boolean }) {
  const draft = useDraft()
  const mappings = useQuery({
    queryKey: ['workspace', 'replication-mappings', draft.project, draft.id],
    queryFn: async () => {
      const [layout, files] = await Promise.all([workspaceApi.readDraftFile(draft.project, draft.id, 'workspace.yaml'), workspaceApi.draftFiles(draft.project, draft.id)])
      return replicationMappingsOf(layout, files.files.map((f) => f.path))
    },
    retry: false,
  })
  const named = replicationOf(text)
  const offered = mappings.data ?? []
  if (named === null && offered.length === 0) return null
  return (
    <div className="card" style={{ marginTop: 10, padding: 10 }} data-testid="wsp-build-replication">
      <strong>Replication mapping</strong>
      <div className="row" style={{ gap: 8, alignItems: 'center', flexWrap: 'wrap', marginTop: 4 }}>
        <label className="hint" htmlFor="wsp-build-replication-pick">The table this model reads is written by</label>
        <select id="wsp-build-replication-pick" className="input mono" value={named ?? ''} disabled={readOnly} onChange={(e) => onText(writeReplication(text, e.target.value === '' ? null : e.target.value))} data-testid="wsp-build-replication-pick">
          <option value="">no mapping (the model declares its columns)</option>
          {named !== null && !offered.includes(named) && <option value={named}>{named} (not in this draft)</option>}
          {offered.map((m) => <option key={m} value={m}>{m}</option>)}
        </select>
      </div>
      {named !== null && <div className="hint" style={{ marginTop: 4 }} data-testid="wsp-build-replication-note">The model's name, columns and grain are the table the mapping writes, from its column cache: refresh that in the Sync project when the source changes.</div>}
    </div>
  )
}
