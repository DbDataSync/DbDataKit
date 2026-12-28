// @vitest-environment happy-dom
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { renderToStaticMarkup } from 'react-dom/server'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { ModuleProvider } from '@dbdatakit/shell'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { BuildDeployPlan, PlanResult } from './BuildDeployPlan'
import type { DeployPlanAnswer } from '../deployPlan'

;(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true

const question = {
  id: 'Q-rename-marts.fct.amount', prompt: 'The column `amount` is gone and `total` is new.', context: ['marts.fct'],
  options: [{ key: 'rename_to', description: 'Rename the column', consequence: 'Keeps its data.', takes_value: true, value_hint: 'new name' }, { key: 'drop', description: 'Drop it' }],
  proposal: { option: 'rename_to', value: 'total', certainty: 'normal', evidence: ['same type'] },
}

/** The Workspace server through the relay and the console's deploys and runs: the first plan asks, the next one (with answers) has a step. */
function fakeConsole() {
  const sent: { inputs: Record<string, string> }[] = []
  const files = new Map<string, string>()
  const reply = (body: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }))
  const fetcher = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = new URL(String(input), 'http://localhost')
    const path = decodeURIComponent(url.pathname)
    const draft = '/relay/ws-1/api/v1/projects/sales/workspaces/ws'
    if (path === '/api/deploys') {
      return reply({ deploys: [{ id: 'd-ops', route: 'operations-package', product: 'runner', outcome: 'ok', name: 'sales-ops', channel: 'dev', version: 3, build: 'b', target: 'r-1', target_name: 'runners-eu', tasks: ['deploy_plan', 'apply_plan'] }] })
    }
    if (path === '/api/deploys/d-ops/runs') {
      const body = JSON.parse(String(init!.body)) as { task: string; inputs: Record<string, string>; answer: boolean }
      sent.push(body)
      const document: DeployPlanAnswer['document'] = body.inputs.answers
        ? { data: { plan: { id: '2026-12-01-ab', steps: [{ id: 's1', type: 'ddl', object: 'marts.fct', description: 'Rename amount to total', risk: 'safe' }] } } }
        : { data: { open_questions: [question] } }
      return reply({ state: 'done', run_id: `run-${sent.length}`, runner: 'r-1', runner_name: 'runners-eu', channel: 'dev', production: false, link: '', answer: { exit_code: body.inputs.answers ? 0 : 1, document, plan_text: body.inputs.answers ? 'id: 2026-12-01-ab' : null } })
    }
    const file = /\/files\/(.+)$/.exec(path)?.[1]
    if (path.startsWith(draft) && file) {
      if (init?.method === 'PUT') { files.set(file, (JSON.parse(String(init.body)) as { content: string }).content); return reply({ path: file, created: true, size: 1 }) }
      const text = files.get(file)
      return text === undefined ? reply({ error: 'no such file' }, 404) : reply({ path: file, content: text })
    }
    return reply({ error: `no ${path}` }, 404)
  })
  return { sent, files, fetcher }
}

let root: Root
let host: HTMLDivElement
const settle = async () => { for (let i = 0; i < 15; i++) await act(async () => { await new Promise((r) => setTimeout(r, 5)) }) }
const q = (sel: string) => host.querySelector(sel) as HTMLElement | null
const click = async (sel: string) => { const el = q(sel); if (!el) throw new Error(`no ${sel} in ${host.innerHTML.slice(0, 3000)}`); await act(async () => { el.click() }); await settle() }

describe('the deploy plan of a Build draft', () => {
  let server: ReturnType<typeof fakeConsole>
  beforeEach(async () => {
    server = fakeConsole()
    vi.stubGlobal('fetch', server.fetcher)
    host = document.createElement('div')
    document.body.appendChild(host)
    root = createRoot(host)
    await act(async () => {
      root.render(
        <ModuleProvider info={{ basePath: '/servers/ws-1', apiBase: '/relay/ws-1' }}>
          <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
            <BuildDeployPlan project="sales" id="ws" paths={['connections/wh.yaml']} canWrite />
          </QueryClientProvider>
        </ModuleProvider>,
      )
    })
    await settle()
  })
  afterEach(() => { act(() => root.unmount()); host.remove(); vi.unstubAllGlobals() })

  it('shows a question with its options and the proposal, chooses nothing, and plans again with the answer it kept in the draft', async () => {
    await click('[data-testid="wsp-plan-make"]')
    expect(server.sent).toEqual([{ task: 'deploy_plan', inputs: { connection: 'wh' }, answer: true }])
    const shown = q('[data-testid="wsp-plan-questions"]')!.textContent!
    expect(shown).toContain('Rename the column')
    expect(shown).toContain('Keeps its data.')
    expect(shown).toContain('same type')
    expect(host.querySelectorAll('input[type=radio]:checked')).toHaveLength(0)
    expect((q('[data-testid="wsp-plan-answer"]') as HTMLButtonElement).disabled).toBe(true)

    await click('[data-testid="wsp-plan-take-proposal"]')
    expect((q('[data-testid="wsp-plan-value"]') as HTMLInputElement).value).toBe('total')
    await click('[data-testid="wsp-plan-answer"]')

    expect(server.files.get('answers/wh.yml')).toBe('answers:\n  - id: Q-rename-marts.fct.amount\n    choice: rename_to\n    value: total\n')
    expect(server.sent[1]!.inputs).toEqual({ connection: 'wh', answers: server.files.get('answers/wh.yml') })
    expect(q('[data-testid="wsp-plan-questions"]')).toBeNull()
    expect(q('[data-testid="wsp-plan-id"]')?.textContent).toBe('2026-12-01-ab')
    expect(q('[data-testid="wsp-plan-step"]')?.textContent).toContain('Rename amount to total')
  })
})

describe('the result of a plan run', () => {
  it('shows the findings of a file the plan refused, and what there is nothing to do', () => {
    const refused = renderToStaticMarkup(<PlanResult answer={{ exit_code: 1, document: { diagnostics: [{ code: 'DDB-411', severity: 'error', title: 'Answer value', found: 'Option takes no value.', fix: 'Remove it.' }], messages: ['noise'] } }} />)
    expect(refused).toContain('DDB-411')
    expect(refused).not.toContain('noise')
    const nothing = renderToStaticMarkup(<PlanResult answer={{ exit_code: 0, document: { messages: ['Nothing to do: every model matches its target and no load applies.'] } }} />)
    expect(nothing).toContain('Nothing to do')
  })
})
