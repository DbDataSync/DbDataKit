import { renderToStaticMarkup } from 'react-dom/server'
import { MemoryRouter } from 'react-router-dom'
import { describe, expect, it } from 'vitest'
import type { SupportMatrix } from '../api'
import { BuildSupportView } from './BuildSupportPanel'

const draw = (matrix: SupportMatrix) => renderToStaticMarkup(<MemoryRouter><BuildSupportView matrix={matrix} /></MemoryRouter>)

describe('the support matrix of a build project', () => {
  it('lists each target the answer has, with each row and the link to the whole matrix', () => {
    const targets = ['sqlserver', 'fabric', 'postgres']
    const html = draw({ version: '3', targets, constructs: [{ construct: 'qualify', cells: [{ status: 'emulated', note: 'a window' }, { status: 'emulated', note: null }, { status: 'emulated', note: null }] }], others: [{ name: 'src', engine: 'oracle' }] })
    for (const t of targets) expect(html).toContain(`>${t}</th>`)
    expect(html).toContain('data-construct="qualify"')
    expect(html).toContain('a window')
    expect(html).toContain('href="/docs/build/reference/matrix"')
    expect(html).toContain('src (oracle)')
  })
  it('says when no connection is of an engine Build builds on', () => {
    expect(draw({ version: '3', targets: [], constructs: [], others: [] })).toContain('no connection of an engine')
  })
})
