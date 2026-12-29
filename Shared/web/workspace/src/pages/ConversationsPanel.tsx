import { useMutation } from '@tanstack/react-query'
import { ErrorBanner } from '@dbdatakit/shell'
import { workspaceApi, type ConversationRun, type ConversationRuns } from '../api'

/** One conversation as it ran: each turn's calls, answer, the knowledge the model was given and whether its checks held. */
function Conversation({ run, onOpen }: { run: ConversationRun; onOpen: (path: string) => void }) {
  return (
    <div data-testid="wsp-conversation" data-file={run.file} data-passed={String(run.passed)} style={{ margin: '10px 0' }}>
      <div className="row" style={{ gap: 8 }}>
        <span className={`badge${run.passed ? '' : ' warn'}`} data-testid="wsp-conversation-verdict">{run.passed ? 'passed' : 'failed'}</span>
        <button type="button" className="btn-link mono" data-testid="wsp-conversation-open" onClick={() => onOpen(run.file)}>{run.file}</button>
        <span className="hint">{run.title}</span>
      </div>
      {run.problem && <div className="error">{run.problem}</div>}
      {run.turns.map((turn, i) => (
        <div key={i} data-testid="wsp-turn" data-passed={String(turn.passed)} style={{ borderLeft: '2px solid var(--line, #ccc)', paddingLeft: 10, margin: '6px 0' }}>
          <div data-testid="wsp-turn-user"><strong>You:</strong> {turn.user}</div>
          {turn.calls.map((c, j) => (
            <div key={j} className="mono hint" data-testid="wsp-turn-call" data-error={String(c.isError)}>{c.tool}({c.arguments}) {c.isError ? 'failed' : 'returned'}: {c.result}</div>
          ))}
          {turn.answer && <div data-testid="wsp-turn-answer"><strong>Agent:</strong> {turn.answer}</div>}
          {turn.given.length > 0 && <div className="hint" data-testid="wsp-turn-given">Given: {turn.given.join(', ')}</div>}
          {turn.checks.map((c, j) => (
            <div key={j} className={c.passed ? 'hint' : 'error'} data-testid="wsp-turn-check" data-passed={String(c.passed)}>{c.passed ? 'held' : 'did not hold'}: {c.check}. {c.message}</div>
          ))}
          {turn.problem && <div className="error" data-testid="wsp-turn-problem">{turn.problem}</div>}
        </div>
      ))}
    </div>
  )
}

/**
 * The Conversations tab of an agent project: runs the scripted conversations of the saved draft. The model's replies are written in each file, so no model is called and no tool does anything: the tools answer from the file's
 * fixtures.
 * Design: docs/agent-tools.md#scripted-test-conversations
 */
export function ConversationsPanel({ project, id, onOpen }: { project: string; id: string; onOpen: (path: string) => void }) {
  const run = useMutation<ConversationRuns, Error, void>({ mutationFn: () => workspaceApi.testConversations(project, id) })
  return (
    <div data-testid="wsp-conversations">
      <div className="hint" style={{ marginBottom: 6 }}>Scripted conversations (<span className="mono">agents/&lt;name&gt;/tests/conversations/</span>) run on the saved draft. The model's replies are written in each file, so no model is called, and tools answer from the file's fixtures.</div>
      <button type="button" className="btn" data-testid="wsp-conversations-run" disabled={run.isPending} onClick={() => run.mutate()}>{run.isPending ? 'Running...' : 'Run conversations'}</button>
      <ErrorBanner error={run.error} />
      {run.data && (
        <div data-testid="wsp-conversations-result" data-ok={String(run.data.ok)} style={{ marginTop: 8 }}>
          <div className={run.data.ok ? 'hint' : 'error'} data-testid="wsp-conversations-message">{run.data.message}</div>
          {run.data.diagnostics.map((d, i) => <div key={i} className="error" data-testid="wsp-conversations-diagnostic">{d.file}{d.line ? `:${d.line}` : ''} {d.code}: {d.message}</div>)}
          {run.data.conversations.map((c) => <Conversation key={c.file} run={c} onOpen={onOpen} />)}
        </div>
      )}
    </div>
  )
}
