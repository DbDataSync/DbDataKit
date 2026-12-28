import { readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import { describe, expect, it } from 'vitest'
import { answersPath, isAnswered, withAnswers, type Question } from './deployPlan'

// the file Build's own loader reads in its unit tests (AnswerFileTests), so the two writers of the format agree
const written = fileURLToPath(new URL('../../../../DbDataBuild/tests/DbDataBuild.Tests.Unit/Golden/answers/workspace-written.yml', import.meta.url))

const rename: Question = {
  id: 'Q-rename-marts.fct.amount', prompt: 'Was `amount` renamed?', context: [],
  options: [{ key: 'rename_to', description: 'It is renamed', takes_value: true, value_hint: 'new column' }, { key: 'drop', description: 'It is dropped' }],
  proposal: { option: 'rename_to', value: 'total', certainty: 'normal', evidence: ['same type'] },
}
const history: Question = { id: 'Q-history-marts.fct.code', prompt: 'History?', context: [], options: [{ key: 'not_backfilled', description: 'No' }, { key: 'leave_null', description: 'Null' }] }

describe('the answers of a deploy plan', () => {
  it('a question is answered when an option is chosen and has the value it takes', () => {
    expect(isAnswered(rename, undefined)).toBe(false)
    expect(isAnswered(rename, { option: 'rename_to', value: ' ', note: '' })).toBe(false)
    expect(isAnswered(rename, { option: 'rename_to', value: 'total', note: '' })).toBe(true)
    expect(isAnswered(rename, { option: 'drop', value: '', note: '' })).toBe(true)
  })
  it('starts the file with what was chosen, and leaves out what was not', () => {
    const text = withAnswers('', [rename, history], { [rename.id]: { option: 'rename_to', value: ' total ', note: 'as agreed' } })
    expect(text).toBe('answers:\n  - id: Q-rename-marts.fct.amount\n    choice: rename_to\n    value: total\n    note: as agreed\n')
  })
  it('adds to the answers that are there, keeping their comments', () => {
    const text = withAnswers('# decided in review\nanswers:\n  - id: Q-history-marts.fct.code\n    choice: not_backfilled\n', [rename], { [rename.id]: { option: 'drop', value: 'ignored', note: '' } })
    expect(text).toContain('# decided in review')
    expect(text).toContain('choice: not_backfilled')
    expect(text).toContain('- id: Q-rename-marts.fct.amount\n    choice: drop')
    expect(text).not.toContain('ignored')
  })
  it('replaces the answer of a question that is asked again', () => {
    const before = 'answers:\n  - id: Q-rename-marts.fct.amount\n    choice: rename_to\n    value: old\n'
    const text = withAnswers(before, [rename], { [rename.id]: { option: 'drop', value: '', note: '' } })
    expect(text).toBe('answers:\n  - id: Q-rename-marts.fct.amount\n    choice: drop\n')
  })
  it('does not write over a file that is not YAML', () => {
    expect(() => withAnswers('answers: [', [rename], {})).toThrow('not valid YAML')
  })
  it('writes the file Build reads, at the place Build defines', () => {
    const text = withAnswers('', [rename, history], {
      [rename.id]: { option: 'rename_to', value: 'total', note: 'kept: as agreed # in review' },
      [history.id]: { option: 'not_backfilled', value: '', note: '' },
    })
    expect(text).toBe(readFileSync(written, 'utf8'))
    expect(answersPath('sqlserver')).toBe('answers/sqlserver.yml')
  })
})
