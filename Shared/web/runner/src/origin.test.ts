import { describe, expect, it } from 'vitest'
import { noteText, workspaceOriginOf, workspaceRunsLink } from './origin'

describe('the draft a version came from', () => {
  it('reads the token a Workspace puts in the note, and links to the draft\'s Runs tab', () => {
    const note = 'From draft d1 of project orders-set, build 0197, published by grace. [workspace:ws-1/orders-set/orders-set/d1]'
    const origin = workspaceOriginOf(note)
    expect(origin).toEqual({ instance: 'ws-1', workspace: 'orders-set', project: 'orders-set', draft: 'd1' })
    expect(workspaceRunsLink(origin!)).toBe('/servers/ws-1/orders-set/orders-set/d1?tab=runs')
    expect(noteText(note)).toBe('From draft d1 of project orders-set, build 0197, published by grace.')
  })
  it('names a project of a workspace of several by its workspace too', () => {
    const origin = workspaceOriginOf('[workspace:ws-1/sales/models/d1]')
    expect(origin).toEqual({ instance: 'ws-1', workspace: 'sales', project: 'models', draft: 'd1' })
    expect(workspaceRunsLink(origin!)).toBe('/servers/ws-1/sales/models/d1?tab=runs')
  })
  it('decodes escaped parts, and a note without the token names no origin', () => {
    expect(workspaceOriginOf('[workspace:ws%201/a%20b/p/d]')).toEqual({ instance: 'ws 1', workspace: 'a b', project: 'p', draft: 'd' })
    expect(workspaceOriginOf('dbdatakit-runner package install (development)')).toBeNull()
    expect(workspaceOriginOf(null)).toBeNull()
    expect(workspaceOriginOf('[workspace:%E0%A4%A/w/p/d]')).toBeNull()
    expect(workspaceOriginOf('[workspace:ws-1/p/d]')).toBeNull()
  })
})
