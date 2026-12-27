import { useState, type ReactNode } from 'react'
import { Field, parseYaml, toYaml } from '@dbdatakit/shell'

/** A multi-line value edited as text of its own, so that what is being typed (a trailing space, a half-written list) is not rewritten under the cursor; it follows the file again when the file changes elsewhere. */
export function TextArea({ value, onText, testId, label, rows = 4, hint }: { value: string; onText: (text: string) => void; testId: string; label: string; rows?: number; hint?: ReactNode }) {
  const [draft, setDraft] = useState(value)
  const [written, setWritten] = useState(value)
  if (value !== written) { setWritten(value); setDraft(value) }
  return (
    <Field label={label}>
      {hint && <span className="hint">{hint}</span>}
      <textarea className="input mono" rows={Math.min(14, Math.max(rows, draft.split('\n').length))} value={draft} spellCheck={false} data-testid={testId}
        onChange={(e) => {
          const text = e.target.value
          setDraft(text)
          const kept = text.replace(/\s+$/, '')
          setWritten(kept)
          onText(kept)
        }} />
    </Field>
  )
}

/** A mapping or a list edited as YAML text: written into the file once it reads as one of them, and said to be unreadable until then. */
export function YamlArea({ value, onValue, testId, label, hint }: { value: unknown; onValue: (value: unknown) => void; testId: string; label: string; hint?: ReactNode }) {
  const [draft, setDraft] = useState(toYaml(value))
  const [written, setWritten] = useState(toYaml(value))
  const [problem, setProblem] = useState<string | null>(null)
  if (toYaml(value) !== written) { setWritten(toYaml(value)); setDraft(toYaml(value)); setProblem(null) }
  return (
    <Field label={label}>
      {hint && <span className="hint">{hint}</span>}
      <textarea className="input mono" rows={Math.min(14, Math.max(4, draft.split('\n').length))} value={draft} spellCheck={false} data-testid={testId}
        onChange={(e) => {
          setDraft(e.target.value)
          const parsed = parseYaml(e.target.value)
          if (parsed.errors.length > 0 || typeof parsed.value !== 'object' || parsed.value === null) { setProblem(parsed.errors[0] ?? 'This is not a mapping yet.'); return }
          setProblem(null)
          setWritten(toYaml(parsed.value))
          onValue(parsed.value)
        }} />
      {problem && <div className="hint warn" data-testid={`${testId}-problem`}>{problem}</div>}
    </Field>
  )
}

/** A name that is renamed in the file when the box is left or Enter is pressed, never key by key. */
export function NameBox({ name, onRename, testId, label }: { name: string; onRename: (to: string) => void; testId: string; label: string }) {
  const [draft, setDraft] = useState(name)
  const [seen, setSeen] = useState(name)
  if (name !== seen) { setSeen(name); setDraft(name) }
  const done = () => { if (draft !== name && draft !== '') onRename(draft); setDraft(name) }
  return <input className="input mono" aria-label={label} value={draft} data-testid={testId} onChange={(e) => setDraft(e.target.value)} onBlur={done} onKeyDown={(e) => { if (e.key === 'Enter') { e.preventDefault(); done() } }} />
}

export const record = (value: unknown): Record<string, unknown> => (value !== null && typeof value === 'object' && !Array.isArray(value) ? (value as Record<string, unknown>) : {})
export const listOf = (value: unknown): unknown[] => (Array.isArray(value) ? value : [])
export const textOf = (value: unknown): string => (value === undefined || value === null ? '' : String(value))
