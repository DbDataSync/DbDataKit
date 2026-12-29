import { useEffect, useState } from 'react'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { ErrorBanner } from '@dbdatakit/shell'
import { workspaceApi } from '../api'

const DEBOUNCE_MS = 400

const REACH_WORDS = { given: 'given from the start', 'in-play': 'given once it is in play', search: 'found by search', none: 'does not reach' } as const

/** Whether a file of an agent project is a knowledge item: a `.md` file under `knowledge/` or `agents/<name>/knowledge/`, other than a README or a `_` file (the Workspace server decides the same). */
export function isKnowledgeFile(path: string): boolean {
  return /^(?:agents\/[^/]+\/)?knowledge\/(?:[^/]+\/)*(?!_)[^/]+\.md$/.test(path) && !/(?:^|\/)readme\.md$/i.test(path)
}

/**
 * Under a knowledge file of an agent project: what the typed text is about and which agents of the project it reaches, without saving it.
 * Design: docs/agent-tools.md#agent-projects
 */
export function KnowledgePreviewPanel({ project, id, path, text }: { project: string; id: string; path: string; text: string }) {
  const [typed, setTyped] = useState(text)
  useEffect(() => {
    const timer = setTimeout(() => setTyped(text), DEBOUNCE_MS)
    return () => clearTimeout(timer)
  }, [text])
  const preview = useQuery({ queryKey: ['workspace', 'knowledge-preview', project, id, path, typed], queryFn: () => workspaceApi.previewKnowledge(project, id, path, typed), placeholderData: keepPreviousData, retry: false })
  const p = preview.data
  return (
    <div data-testid="wsp-knowledge-preview" style={{ marginTop: 10 }}>
      <ErrorBanner error={preview.error} />
      {p && p.diagnostics.map((d, i) => <div key={i} className="error" data-testid="wsp-knowledge-diagnostic">{d.line ? `line ${d.line}: ` : ''}{d.message}</div>)}
      {p?.title && (
        <>
          <div data-testid="wsp-knowledge-about" className="hint">{p.role} "{p.title}", about {p.subjects.length === 0 ? 'nothing in particular' : p.subjects.join(', ')}</div>
          <div data-testid="wsp-knowledge-reaches">
            {p.agents.length === 0 && <div className="hint">The project has no agent that reads it.</div>}
            {p.agents.map((a) => (
              <div key={a.agent} className="grid-row" data-testid="wsp-knowledge-agent" data-agent={a.agent} data-reach={a.reach} style={{ gap: 8, flexWrap: 'wrap' }}>
                <span className="mono">{a.agent}</span>
                <span className={`badge${a.reach === 'none' ? ' warn' : ''}`}>{REACH_WORDS[a.reach]}</span>
                <span className="hint">{a.why}</span>
              </div>
            ))}
          </div>
        </>
      )}
    </div>
  )
}
