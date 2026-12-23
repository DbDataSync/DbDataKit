import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { ApiError } from '../api/http'
import { failureIdOf, failureText } from './failureText'
import { FailureDetailView, type FailureDetailRecord, type FailureDetailViewProps } from './FailureDetail'

const detail: FailureDetailRecord = {
  id: '3f9c2a7d41e0b865', at: '2026-12-20T10:00:00Z', where: "the step 'load'", words: 'The statement was not accepted by the server. [db 42703]',
  kind: 'statement', code: '42703', engine_message: 'column "regoin" does not exist', engine_code: '42703',
  exceptions: [{ type: 'Npgsql.PostgresException', message: '42703: column "regoin" does not exist', stack_trace: 'at Orders.Load()' }],
}
const props = (over: Partial<FailureDetailViewProps> = {}): FailureDetailViewProps => ({ id: detail.id, canRead: true, detail: null, error: null, busy: false, onShow: () => {}, ...over })
const html = (over?: Partial<FailureDetailViewProps>) => renderToStaticMarkup(FailureDetailView(props(over)))

describe('the detail of a failure', () => {
  it('gives the words and the id', () => {
    expect(failureText('The statement was not accepted by the server.', 'abc')).toBe('The statement was not accepted by the server. (failure abc)')
    expect(failureText('Stopped.', null)).toBe('Stopped.')
  })

  it('tells a viewer to ask an administrator, with the id, and offers no button', () => {
    const page = html({ canRead: false })
    expect(page).toContain('failure-detail-ask')
    expect(page).toContain(detail.id)
    expect(page).not.toContain('failure-detail-show')
  })

  it('offers an administrator the detail, and shows the engine message and the stack once read', () => {
    expect(html()).toContain('failure-detail-show')
    const page = html({ detail })
    expect(page).toContain('column &quot;regoin&quot; does not exist')
    expect(page).toContain('at Orders.Load()')
  })

  it('says when the service no longer keeps it', () => {
    expect(html({ error: new ApiError(404, 'not found') })).toContain('failure-detail-gone')
  })
})

describe('the id an error names', () => {
  it('reads the failure a service answered beside its words, or the id in the words', () => {
    expect(failureIdOf(new ApiError(500, 'The service could not complete the request. (failure 3f9c2a7d41e0b865)', { error: '...', failure: '3f9c2a7d41e0b865' }))).toBe('3f9c2a7d41e0b865')
    expect(failureIdOf(new Error('The statement was not accepted by the server. [db 42703] (failure 0123456789abcdef0123456789abcdef)'))).toBe('0123456789abcdef0123456789abcdef')
    expect(failureIdOf(new ApiError(403, 'Only an administrator may do this.'))).toBeNull()
    expect(failureIdOf(null)).toBeNull()
  })
})
