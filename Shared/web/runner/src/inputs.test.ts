import { describe, expect, it } from 'vitest'
import { parseInputs } from './inputs'

describe('the inputs of a run', () => {
  it('reads name=value lines and names the first that is not one', () => {
    expect(parseInputs('a=1\n\n b = two words \r\nc=')).toEqual({ inputs: { a: '1', b: 'two words', c: '' }, problem: null })
    expect(parseInputs('').inputs).toEqual({})
    expect(parseInputs('a=1\nnope').problem).toBe('"nope" is not name=value.')
    expect(parseInputs('1a=1').problem).toContain('not an input name')
    expect(parseInputs('a=1\na=2').problem).toContain('twice')
  })
})
