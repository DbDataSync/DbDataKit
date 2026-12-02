// @vitest-environment happy-dom
import { act, useState } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { renderToStaticMarkup } from 'react-dom/server'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import type { GridColumn } from './cells'
import { GridView } from './GridView'
import { TableFileEditor } from './TableFileEditor'

;(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true

const model: GridColumn[] = [
  { name: 'customer_id', kind: 'int64', type: 'BIGINT', nullable: false, key: true },
  { name: 'name', kind: 'string', type: 'VARCHAR' },
  { name: 'joined_on', kind: 'date', type: 'DATE' },
]

let host: HTMLDivElement
let root: Root
let text = ''
beforeEach(() => { host = document.createElement('div'); document.body.appendChild(host); root = createRoot(host) })
afterEach(() => { act(() => root.unmount()); host.remove() })

function Harness({ initial }: { initial: string }) {
  const [t, setT] = useState(initial)
  text = t
  return <TableFileEditor text={t} onText={setT} model={model} />
}

const cell = (row: number, column: number) => host.querySelector<HTMLInputElement>(`[data-testid="dg-cell"][data-row="${row}"][data-column="${column}"]`)!

function paste(target: HTMLElement, data: string) {
  const event = new Event('paste', { bubbles: true, cancelable: true }) as Event & { clipboardData: { getData(type: string): string } }
  event.clipboardData = { getData: (type: string) => (type === 'text/plain' ? data : '') }
  act(() => { target.dispatchEvent(event) })
}

function type(input: HTMLInputElement, value: string) {
  const setter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')!.set!
  act(() => { setter.call(input, value); input.dispatchEvent(new Event('input', { bubbles: true })) })
}

describe('a table file in the grid', () => {
  it('starts a new file from the model, takes three rows pasted from a spreadsheet, flags a bad date, and writes the fixed rows', () => {
    act(() => root.render(<Harness initial="" />))
    act(() => host.querySelector<HTMLButtonElement>('[data-testid="dg-use-model"]')!.click())
    expect(text).toBe('columns: [customer_id, name, joined_on]\nrows:\n  - [null, null, null]\n')

    paste(cell(0, 0), 'customer_id\tname\tjoined_on\r\n1\tAda\t2024-01-05\r\n2\tGrace\t2024-02-30\r\n3\tLinus\t2024-03-09\r\n')
    expect(host.querySelector('[data-testid="dg-paste-note"]')!.textContent).toContain('Pasted 3 rows; the first row named the columns')
    expect(host.querySelectorAll('[data-testid="dg-edit-row"]')).toHaveLength(3)
    expect(cell(1, 2).dataset.problem).toBe('A date as YYYY-MM-DD.')
    expect(host.querySelectorAll('[data-testid="dg-problem"]')).toHaveLength(1)

    type(cell(1, 2), '2024-02-29')
    expect(cell(1, 2).dataset.problem).toBeUndefined()
    expect(host.querySelector('[data-testid="dg-problems"]')).toBeNull()
    expect(text).toBe('columns: [customer_id, name, joined_on]\nrows:\n  - [1, Ada, 2024-01-05]\n  - [2, Grace, 2024-02-29]\n  - [3, Linus, 2024-03-09]\n')
  })

  it('adds and removes rows, and a cleared key cell is flagged', () => {
    act(() => root.render(<Harness initial={'columns: [customer_id, name]\nrows:\n  - [1, Ada]\n'} />))
    act(() => host.querySelector<HTMLButtonElement>('[data-testid="dg-add-row"]')!.click())
    expect(text).toContain('  - [null, null]')
    expect(cell(1, 0).dataset.problem).toBe('A key column needs a value.')
    act(() => host.querySelectorAll<HTMLButtonElement>('[data-testid="dg-remove-row"]')[1]!.click())
    expect(text).toBe('columns: [customer_id, name]\nrows:\n  - [1, Ada]\n')
  })

  it('a range pasted on an empty grid goes under the last row', () => {
    act(() => root.render(<Harness initial={'columns: [customer_id, name]\nrows: []\n'} />))
    paste(host.querySelector<HTMLElement>('[data-testid="dg-edit"]')!, '7\tZoe\r\n')
    expect(text).toBe('columns: [customer_id, name]\nrows:\n  - [7, Zoe]\n')
  })

  it('read only, it shows the rows and changes nothing', () => {
    const html = renderToStaticMarkup(<TableFileEditor text={'columns: [customer_id]\nrows:\n  - [1]\n'} model={model} readOnly />)
    expect(html).toContain('readOnly=""')
    expect(html).not.toContain('dg-add-row')
  })

  it('a file the grid cannot show says to edit it as YAML', () => {
    expect(renderToStaticMarkup(<TableFileEditor text={'columns: [a\n'} />)).toContain('edit it as YAML')
  })
})

it('the read-only grid takes a pasted range when the host asks for it', () => {
  let got: string[][] = []
  act(() => root.render(<GridView columns={[{ name: 'a', kind: 'string' }]} rows={[]} offset={0} limit={10} onPaste={(cells) => { got = cells }} />))
  const grid = host.querySelector<HTMLElement>('[data-testid="dg-grid"]')!
  expect(grid.tabIndex).toBe(0)
  paste(grid, 'x\ty\r\n')
  expect(got).toEqual([['x', 'y']])
})
