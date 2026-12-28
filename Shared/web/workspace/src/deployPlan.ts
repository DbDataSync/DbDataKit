// The deploy plan of a Build project: the answer of the operations task `deploy_plan` (Design: docs/publishing.md#a-build-projects-deploy-plan), the choices a person makes for its questions and the answers
// file of the draft that keeps them, in Build's own format (`schemas/answers.schema.json`), at the place Build's library defines (`answers-file.json`, which `AnswerFileLoader.PathOf` reads too).
import { appendAt, parseYaml, toYaml } from '@dbdatakit/shell'
import place from '../../../src/DbDataKit.Build.Models/answers-file.json'

/** The task of the operations package that makes a plan (`BuildOperations.DeployPlan`). */
export const DEPLOY_PLAN = 'deploy_plan'

export interface QuestionOption { key: string; description: string; consequence?: string; takes_value?: boolean; value_hint?: string }
export interface Question {
  id: string; prompt: string; context: string[]; options: QuestionOption[]
  proposal?: { option: string; value?: string; certainty: string; evidence: string[] }
}
export interface Finding { code: string; severity: string; title: string; found: string; fix?: string }
export interface PlanStepLine { id: string; type: string; object: string; description: string; risk: string }

/** What the task answers: the command's document (the plan cut to its steps) and the plan's text. */
export interface DeployPlanAnswer {
  exit_code: number
  document: {
    data?: { open_questions?: Question[]; plan?: { id: string; steps: PlanStepLine[] }; blocked?: string[]; skipped?: string[] }
    diagnostics?: Finding[]; messages?: string[]; errors?: string[]
  }
  plan_text?: string | null
}

/** A choice the person made for one question: the option, the value where the option takes one, and a note. */
export interface Choice { option: string; value: string; note: string }

/** The file of the draft that keeps the answers for a connection (`answers/sqlserver.yml`). */
export const answersPath = (connection: string): string => `${place.folder}/${connection}${place.extension}`

export const optionOf = (question: Question, key: string | undefined): QuestionOption | undefined => question.options.find((o) => o.key === key)

/** Whether the question is answered: an option is chosen, and it has its value if it takes one. */
export function isAnswered(question: Question, choice: Choice | undefined): boolean {
  const option = optionOf(question, choice?.option)
  return option !== undefined && (!option.takes_value || choice!.value.trim() !== '')
}

interface Entry { id: string; choice: string; value?: string; note?: string }

/**
 * The answers file with the choices written into it. An answer for a question already in the file is replaced, the others stay; a file that has no answer yet is started. Throws when the file is not YAML,
 * so an edit by hand is not written over.
 */
export function withAnswers(text: string, questions: readonly Question[], choices: Record<string, Choice>): string {
  const entries: Entry[] = questions.filter((q) => isAnswered(q, choices[q.id])).map((q) => {
    const chosen = choices[q.id]!
    const value = optionOf(q, chosen.option)!.takes_value ? chosen.value.trim() : ''
    return { id: q.id, choice: chosen.option, ...(value ? { value } : {}), ...(chosen.note.trim() ? { note: chosen.note.trim() } : {}) }
  })
  const parsed = parseYaml(text)
  if (parsed.errors.length > 0) throw new Error(`The answers file is not valid YAML (${parsed.errors[0]}). Correct it, or delete it, and plan again.`)
  const kept = (parsed.value as { answers?: unknown } | undefined)?.answers
  const existing = Array.isArray(kept) ? (kept as Entry[]) : []
  const replaced = new Set(entries.map((e) => e.id))
  if (existing.length > 0 && !existing.some((e) => replaced.has(e.id))) return entries.reduce((out, e) => appendAt(out, ['answers'], e), text)
  return toYaml({ answers: [...existing.filter((e) => !replaced.has(e.id)), ...entries] }) + '\n'
}
