// @vitest-environment happy-dom
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { ConversationsPanel } from './pages/ConversationsPanel'
import { KnowledgePreviewPanel, isKnowledgeFile } from './pages/KnowledgePreviewPanel'

;(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true

let root: Root
let host: HTMLDivElement

async function settle() { for (let i = 0; i < 10; i++) await act(async () => { await new Promise((r) => setTimeout(r, 5)) }) }

async function mount(node: React.ReactNode) {
  host = document.createElement('div')
  document.body.appendChild(host)
  root = createRoot(host)
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  await act(async () => { root.render(<QueryClientProvider client={client}>{node}</QueryClientProvider>) })
  await settle()
}

const byId = (id: string) => [...host.querySelectorAll(`[data-testid="${id}"]`)] as HTMLElement[]
const answer = (body: unknown) => vi.stubGlobal('fetch', vi.fn(() => Promise.resolve(new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } }))))

afterEach(async () => { await act(async () => root.unmount()); host.remove(); vi.unstubAllGlobals() })

describe('an agent project', () => {
  it('runs the scripted conversations and shows each turn and check', async () => {
    answer({
      ok: false, message: '0 of 1 conversation(s) passed.', diagnostics: [],
      conversations: [{ agent: 'helper', file: 'agents/helper/tests/conversations/who.yml', title: 'Who', passed: false, problem: null, turns: [{ user: 'Who?', calls: [{ tool: 'user_list', arguments: '{}', result: '[]', isError: false }], answer: 'Ana.', given: ['naming.md'], checks: [{ check: 'tools-called: role_list', passed: false, message: 'role_list was not called.' }], passed: false, problem: null }] }],
    })
    const opened: string[] = []
    await mount(<ConversationsPanel project="helper" id="ws-a" onOpen={(p) => opened.push(p)} />)
    await act(async () => byId('wsp-conversations-run')[0].click())
    await settle()

    expect(byId('wsp-conversation-verdict')[0].textContent).toBe('failed')
    expect(byId('wsp-turn-answer')[0].textContent).toContain('Ana.')
    expect(byId('wsp-turn-given')[0].textContent).toContain('naming.md')
    expect(byId('wsp-turn-check')[0].textContent).toContain('role_list was not called.')
    await act(async () => byId('wsp-conversation-open')[0].click())
    expect(opened).toEqual(['agents/helper/tests/conversations/who.yml'])
  })

  it('says which agents the knowledge file as typed reaches', async () => {
    answer({ path: 'knowledge/naming.md', title: 'Name people', role: 'instruction', subjects: ['semantic-model:Sales'], diagnostics: [], agents: [{ agent: 'helper', reach: 'given', why: 'The agent works on semantic-model:Sales.' }] })
    await mount(<KnowledgePreviewPanel project="helper" id="ws-a" path="knowledge/naming.md" text="x" />)

    expect(byId('wsp-knowledge-about')[0].textContent).toContain('semantic-model:Sales')
    expect(byId('wsp-knowledge-agent')[0].getAttribute('data-reach')).toBe('given')
  })

  it('takes the files its project kind calls knowledge items', () => {
    const kind = { name: 'k', title: 'K', description: '', buildable: false, publishes: [], knowledge_files: '^knowledge/.+[.]md$' }
    expect(isKnowledgeFile(kind, 'knowledge/naming.md')).toBe(true)
    expect(isKnowledgeFile(kind, 'skills/x/SKILL.md')).toBe(false)
    expect(isKnowledgeFile({ ...kind, knowledge_files: null }, 'knowledge/naming.md')).toBe(false)
    expect(isKnowledgeFile(undefined, 'knowledge/naming.md')).toBe(false)
  })
})
