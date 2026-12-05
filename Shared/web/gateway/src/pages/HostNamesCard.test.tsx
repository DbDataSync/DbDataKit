import { isValidElement, type ReactElement, type ReactNode } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it, vi } from 'vitest'
import { EMPTY_LIST } from '../hostNames'
import type { HostNameList, HostNamesAnswer } from '../types'
import { HostNamesView, type HostNamesViewProps } from './HostNamesCard'

const saved = (over: Partial<HostNamesAnswer> = {}): HostNamesAnswer => ({ ...EMPTY_LIST, signInUrl: null, appsUrl: null, warnings: [], ...over })
const props = (over: Partial<HostNamesViewProps> = {}): HostNamesViewProps => ({
  loading: false, loadError: null, saved: saved(), list: EMPTY_LIST, portText: '', allowed: true, busy: false, refusal: null, onList: () => {}, onPortText: () => {}, onSave: () => {}, ...over,
})

function find(node: ReactNode, testId: string): ReactElement<Record<string, unknown>> | undefined {
  if (Array.isArray(node)) { for (const child of node) { const found = find(child, testId); if (found) return found } return undefined }
  if (!isValidElement(node)) return undefined
  const element = node as ReactElement<Record<string, unknown>>
  if (element.props['data-testid'] === testId) return element
  return find(element.props.children as ReactNode, testId)
}

const tree = (over?: Partial<HostNamesViewProps>) => HostNamesView(props(over))
const html = (over?: Partial<HostNamesViewProps>) => renderToStaticMarkup(tree(over))

describe('the host-name list on the server settings screen', () => {
  it('says the list is empty and adds a name', () => {
    const onList = vi.fn()
    expect(html()).toContain('No names yet')
    ;(find(tree({ onList }), 'host-names-add')!.props.onClick as () => void)()
    expect(onList).toHaveBeenCalledWith({ ...EMPTY_LIST, names: [{ name: '' }] })
    expect(find(tree(), 'host-names-save')!.props.disabled).toBe(true)
  })

  it('shows each name with its certificate, marks, warnings and the addresses the list gives, and saves an edit', () => {
    const list: HostNameList = { names: [{ name: 'data.example.com', certificate: 'secret:dbdatakit:gateway:cert' }, { name: '*.apps.example.com' }], signInHost: 'data.example.com', defaultAppHost: null, publicPort: 443 }
    const answer = saved({ ...list, signInUrl: 'https://data.example.com/identity', appsUrl: null, warnings: [{ name: '*.apps.example.com', problem: 'dbdatakit-check.apps.example.com does not resolve.' }, { name: null, problem: 'No default app host is marked.' }] })
    const onSave = vi.fn()
    const edited = { ...list, defaultAppHost: 'data.example.com' }
    const t = tree({ saved: answer, list: edited, portText: '443', onSave })
    expect(find(t, 'host-name-0-certificate')!.props.value).toBe('secret:dbdatakit:gateway:cert')
    expect(find(t, 'host-name-0-sign-in')!.props.checked).toBe(true)
    expect(find(t, 'host-name-1-sign-in')!.props.disabled).toBe(true)          // a wildcard is never marked
    const text = html({ saved: answer, list: edited, portText: '443' })
    expect(text).toContain('dbdatakit-check.apps.example.com does not resolve.')
    expect(text).toContain('No default app host is marked.')
    expect(text).toContain('https://data.example.com/identity')
    const save = find(t, 'host-names-save')!
    expect(save.props.disabled).toBe(false)
    ;(save.props.onClick as () => void)()
    expect(onSave).toHaveBeenCalled()
  })

  it('keeps Save off for a wrong name or port, and while a viewer looks', () => {
    const wrong: HostNameList = { ...EMPTY_LIST, names: [{ name: '10.0.0.1' }] }
    expect(html({ list: wrong })).toContain('IP address')
    expect(find(tree({ list: wrong }), 'host-names-save')!.props.disabled).toBe(true)
    expect(find(tree({ list: { ...EMPTY_LIST, names: [{ name: 'a.example.com' }] }, portText: '99999' }), 'host-names-save')!.props.disabled).toBe(true)
    expect(find(tree({ list: { ...EMPTY_LIST, names: [{ name: 'a.example.com' }] }, allowed: false }), 'host-names-save')!.props.disabled).toBe(true)
    expect(html({ refusal: 'signInHost names other.example.com, which is not on the list.' })).toContain('not on the list')
  })
})
