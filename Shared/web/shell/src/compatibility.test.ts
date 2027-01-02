import { describe, expect, it } from 'vitest'
import { ApiError } from './api/http'
import { compatibilityHold } from './compatibility'

describe('compatibilityHold', () => {
  it('reads the readers a held move breaks and leaves every other failure alone', () => {
    const finding = { reader: 'dbdatakit://r~prod/build-model/sales-dw/fct_orders', project: 'sales-dw', kind: 'build-model', name: 'fct_orders', table: 'postgres://dw/dw.staging.orders', column: 'amount', change: 'removed', text: "'fct_orders' of 'sales-dw' reads 'amount'" }
    const held = new ApiError(409, 'held', { code: 'compatibility', error: 'Serving erp-copy breaks 1 reader', findings: [finding], not_checked: ['Edge gateway did not answer'] })
    expect(compatibilityHold(held)).toEqual({ message: 'Serving erp-copy breaks 1 reader', findings: [finding], saved: [], notChecked: ['Edge gateway did not answer'] })
    expect(compatibilityHold(new ApiError(409, 'no', { code: 'preflight' }))).toBeNull()
    expect(compatibilityHold(new Error('x'))).toBeNull()
  })
  it('reads the saved items a held change breaks, each member counted in words', () => {
    const held = new ApiError(409, 'held', { code: 'compatibility', error: 'Retiring breaks what people saved.', findings: [], saved_readers: [{ member: 'revenue', text: "'revenue' is used by 2 saved user dashboards" }] })
    expect(compatibilityHold(held)?.saved).toEqual(["'revenue' is used by 2 saved user dashboards"])
  })
})
