import { useMemo } from 'react'
import { SchemaSet, schemaFor } from '@dbdatakit/shell'
import type { ProjectKindInfo } from '../api'
import { liveState } from '../editors'
import type { LiveCheck } from '../useLiveCheck'
import { StructuredEditor } from './StructuredPanel'

/**
 * A file of a kind added by the recipe, as the form made from the schema the server says the kind shows it with, or as YAML, with the kind's check
 * beside it (`DbDataWorkspace/README.md`, "Adding a kind of project"). The kind's own check on the server is the authority; the schema only says
 * which settings the form offers.
 */
export function KindFileEditor({ kind, path, text, onText, readOnly, live, onOpen }: { kind: ProjectKindInfo; path: string; text: string; onText: (text: string) => void; readOnly: boolean; live: LiveCheck; onOpen?: (path: string) => void }) {
  const schemas = useMemo(() => new SchemaSet(kind.schemas ?? {}), [kind])
  const association = schemaFor(kind.files ?? [], path)
  if (!association) return null
  const state = liveState({ text, checkedText: live.checkedText, failed: live.failed, running: live.running })
  const notes = live.failed ? <div className="banner error" role="alert" style={{ marginTop: 10 }} data-testid="wsp-live-failed"><span className="mark">!</span><span>{live.failed}</span></div> : null
  return <StructuredEditor schemas={schemas} schema={association.schema} path={path} text={text} onText={onText} readOnly={readOnly} diagnostics={live.diagnostics} state={state} summary={`A ${kind.title} ${association.kind}`} notes={notes} onOpen={onOpen} />
}
