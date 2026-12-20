import { afterEach, describe, expect, it, vi } from 'vitest'
import { auditLine, bitsOf, isOdbcProxy, isSourceName, loginReference, loginsIn, proxyApi, withPasswordKey, writeBody } from './odbcProxy'
import { PRODUCT } from '@dbdatakit/shell'

afterEach(() => vi.unstubAllGlobals())

describe('the ODBC proxy screen', () => {
  const access = 'Driver={Microsoft Access Driver (*.mdb, *.accdb)};Dbq=C:\\data\\sales.accdb;Uid=reader'

  it('knows the proxy by its two programs and names the drivers each reads with', () => {
    expect(isOdbcProxy(PRODUCT.proxyX64)).toBe(true)
    expect(isOdbcProxy(PRODUCT.proxyX32)).toBe(true)
    expect(isOdbcProxy(PRODUCT.gateway)).toBe(false)
    expect(bitsOf(PRODUCT.proxyX32)).toBe('32-bit')
    expect(bitsOf(PRODUCT.proxyX64)).toBe('64-bit')
  })

  it('finds the logins of the source its connection string names, and adds a password key once', () => {
    expect(loginReference('sales')).toBe('secret:dbdatakit:proxy:source:sales')
    expect(loginsIn('sales', access)).toEqual([])
    const withPassword = withPasswordKey('sales', access)
    expect(withPassword).toBe(`${access};PWD=secret:dbdatakit:proxy:source:sales`)
    expect(withPasswordKey('sales', withPassword)).toBe(withPassword)
    expect(loginsIn('sales', `${withPassword};AccountKey=secret:dbdatakit:proxy:source:sales:key;X=secret:dbdatakit:proxy:source:hr`))
      .toEqual(['secret:dbdatakit:proxy:source:sales', 'secret:dbdatakit:proxy:source:sales:key'])
    expect(isSourceName('sales')).toBe(true)
    expect(isSourceName('1sales')).toBe(false)
  })

  it('sends a typed login only, and the version a change is made over', () => {
    expect(writeBody(` ${access} `, null, {})).toEqual({ connection_string: access })
    expect(writeBody(access, 'v1', { 'secret:dbdatakit:proxy:source:sales': 'pw', 'secret:dbdatakit:proxy:source:sales:key': '' }))
      .toEqual({ connection_string: access, version: 'v1', logins: { 'secret:dbdatakit:proxy:source:sales': 'pw' } })
  })

  it('publishes through the relay as the signed-in person, and carries the proxy\'s refusal', async () => {
    const calls: { url: string; init: RequestInit }[] = []
    vi.stubGlobal('fetch', vi.fn(async (url: string, init: RequestInit) => {
      calls.push({ url, init })
      return new Response(JSON.stringify({ error: 'A credential key of the connection string holds a value' }), { status: 400, headers: { 'Content-Type': 'application/json' } })
    }))
    await expect(proxyApi.save('p1', 'sales', `${access};PWD=x`, null, {})).rejects.toThrow('holds a value')
    expect(calls[0]!.url).toBe('/relay/p1/api/v1/sources/sales')
    expect(calls[0]!.init.method).toBe('PUT')
    expect(JSON.parse(calls[0]!.init.body as string)).toEqual({ connection_string: `${access};PWD=x` })
  })

  it('says each audit line in words: a person\'s change, and a group\'s read with the run it was for', () => {
    const base = { at: '2026-12-16T10:00:00Z', consoleId: 'c1', tokenId: 't1', target: 'sales' }
    expect(auditLine({ ...base, userId: 'u1', userName: 'Ada', command: 'source.write', outcome: 'ok', detail: null })).toBe('Ada: write of sales, ok')
    expect(auditLine({ ...base, userId: 'runner-group-1', userName: null, command: 'source.query', outcome: 'ok', detail: 'for run:42' }))
      .toBe('group runner-group-1 (for run:42): query of sales, ok')
  })
})
