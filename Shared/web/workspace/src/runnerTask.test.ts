import { describe, expect, it } from 'vitest'
import { channelProblem, defaultRunnerTaskPlace } from './runnerTask'

describe('where one of the set\'s tasks runs on a Runner', () => {
  it('is staged where the draft was last deployed to a Runner, production included, else in dev', () => {
    const version = (channel: string) => ({ deploy: 'd', build: 'b', target: 'r-2', targetName: 'etl', package: 'p', channel, version: '1', mode: 'stage', tasks: [] })
    expect(defaultRunnerTaskPlace(version('test'), [{ id: 'r-1' }])).toEqual({ runner: 'r-2', channel: 'test' })
    expect(defaultRunnerTaskPlace(version('prod'), [{ id: 'r-1' }])).toEqual({ runner: 'r-2', channel: 'prod' })
    expect(defaultRunnerTaskPlace(null, [{ id: 'r-1' }])).toEqual({ runner: 'r-1', channel: 'dev' })
    expect(defaultRunnerTaskPlace(null, [])).toBeNull()
  })
  it('takes production as any other channel, and refuses a malformed one in words', () => {
    expect(channelProblem('prod')).toBeNull()
    expect(channelProblem('dev')).toBeNull()
    expect(channelProblem('Dev X')).toContain('lower-case')
  })
})
