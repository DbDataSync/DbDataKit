// What the tests of a file's form share: the form held on text the test can read, and typing into it as a person does (React reads the change from the native setter).
import { act, useState, type ReactNode } from 'react'
import { createRoot, type Root } from 'react-dom/client'

;(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true

let root: Root | null = null
export let host: HTMLDivElement
export const current = { text: '' }

function Held({ initial, render }: { initial: string; render: (text: string, onText: (t: string) => void) => ReactNode }) {
  const [text, setText] = useState(initial)
  current.text = text
  return <>{render(text, setText)}</>
}

export async function mountOn(initial: string, render: (text: string, onText: (t: string) => void) => ReactNode) {
  host = document.createElement('div')
  document.body.appendChild(host)
  root = createRoot(host)
  await act(async () => { root!.render(<Held initial={initial} render={render} />) })
}

export function unmount() {
  act(() => root?.unmount())
  host?.remove()
  root = null
}

export const one = (testId: string) => host.querySelector(`[data-testid="${testId}"]`) as HTMLElement | null
function need(testId: string): HTMLElement {
  const el = one(testId)
  if (!el) throw new Error(`no ${testId} in ${host.innerHTML.slice(0, 2000)}`)
  return el
}

export async function click(testId: string) { await act(async () => { need(testId).click() }) }

export async function type(testId: string, value: string) {
  const el = need(testId) as HTMLInputElement
  const proto = el.tagName === 'TEXTAREA' ? HTMLTextAreaElement.prototype : el.tagName === 'SELECT' ? HTMLSelectElement.prototype : HTMLInputElement.prototype
  await act(async () => {
    Object.getOwnPropertyDescriptor(proto, 'value')!.set!.call(el, value)
    el.dispatchEvent(new Event(el.tagName === 'SELECT' ? 'change' : 'input', { bubbles: true }))
  })
}

/** Leaves a box, as a person tabbing on does. */
export async function leave(testId: string) { await act(async () => { need(testId).dispatchEvent(new FocusEvent('focusout', { bubbles: true })) }) }
