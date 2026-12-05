import { describe, expect, it } from 'vitest'
import { EMPTY_LIST, addName, changed, nameProblem, publicPort, removeName, setField, toBody, toggleMark } from './hostNames'
import type { HostNameList } from './types'

const list = (names: string[], over: Partial<HostNameList> = {}): HostNameList => ({ ...EMPTY_LIST, names: names.map((name) => ({ name })), ...over })

describe('the host-name list', () => {
  it('accepts names and one-label wildcards and says what is wrong with the others', () => {
    expect(nameProblem('Data.Example.com.', list(['x']), 0)).toBeNull()
    expect(nameProblem('*.apps.example.com', list(['x']), 0)).toBeNull()
    expect(nameProblem('', list(['']), 0)).toContain('Type a name')
    expect(nameProblem('10.1.2.3', list(['x']), 0)).toContain('IP address')
    expect(nameProblem('*.com', list(['x']), 0)).toContain('at least two labels')
    expect(nameProblem('a.*.example.com', list(['x']), 0)).toContain('whole first label')
    expect(nameProblem('a_b.example.com', list(['x']), 0)).toContain('not a DNS name')
    expect(nameProblem('A.example.com', list(['a.example.com', 'A.example.com']), 1)).toContain('twice')
  })

  it('moves a mark with a renamed name, drops it with a removed one, and never marks a wildcard', () => {
    let l = toggleMark(list(['data.example.com', '*.apps.example.com']), 'signInHost', 0)
    expect(l.signInHost).toBe('data.example.com')
    expect(toggleMark(l, 'defaultAppHost', 1).defaultAppHost).toBeNull()
    l = setField(l, 0, 'name', 'Home.Example.com')
    expect(l.signInHost).toBe('home.example.com')
    expect(removeName(l, 0).signInHost).toBeNull()
    expect(toggleMark(l, 'signInHost', 0).signInHost).toBeNull()
    expect(addName(l).names).toHaveLength(3)
  })

  it('reads the public port and sends names normalized without empty certificate fields', () => {
    expect(publicPort('')).toBeNull()
    expect(publicPort('443')).toBe(443)
    expect(publicPort('70000')).toBeUndefined()
    expect(publicPort('4.5')).toBeUndefined()
    const edited = setField(setField(list(['Data.Example.com.']), 0, 'certificate', ' secret:dbdatakit:gateway:cert '), 0, 'certificatePassword', '  ')
    expect(toBody(edited).names).toEqual([{ name: 'data.example.com', certificate: 'secret:dbdatakit:gateway:cert' }])
    expect(changed(list(['data.example.com']), list(['Data.Example.com']))).toBe(false)
    expect(changed(list(['data.example.com']), list(['data.example.com'], { publicPort: 443 }))).toBe(true)
  })
})
