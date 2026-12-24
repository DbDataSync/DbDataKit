import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { MemoryRouter } from 'react-router-dom'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { parseYaml } from '@dbdatakit/shell'
import { syncNameProblem } from '../syncSchemas'
import { SKELETONS, SCRIPT_KINDS, newScriptFiles, scriptManifestPath, scriptsOf } from '../syncScripts'
import { ScriptTestView, SyncScriptsPanel, testRows } from './SyncScriptsPanel'
import type { ScriptTest } from '../api'

const paths = ['config/scripts/upper-name.yaml', 'config/scripts/upper-name.csx', 'config/scripts/clean.yaml', 'config/replications/orders/task.yaml']

const panel = (canWrite: boolean) => renderToStaticMarkup(
  <MemoryRouter><QueryClientProvider client={new QueryClient()}>
    <SyncScriptsPanel project="orders-set" id="draft" paths={paths} canWrite={canWrite} busy={false} onOpen={() => {}} onCreate={() => {}} />
  </QueryClientProvider></MemoryRouter>,
)

describe('the scripts of a Sync draft', () => {
  it('are the manifests in config/scripts, by name', () => {
    expect(scriptsOf(paths)).toEqual(['clean', 'upper-name'])
    expect(scriptsOf(['README.md'])).toEqual([])
  })
  it('make a new script as a manifest in the current format and the code of its slot, refusing a taken or malformed name', () => {
    for (const kind of SCRIPT_KINDS) {
      const [manifest, code] = newScriptFiles('mine', kind)
      expect(manifest.path).toBe('config/scripts/mine.yaml')
      expect(code.path).toBe('config/scripts/mine.csx')
      const parsed = parseYaml(manifest.text)
      expect(parsed.errors).toEqual([])
      expect(parsed.value).toMatchObject({ schemaVersion: 1, name: 'mine', kind, language: 'CSharp', enabled: true })
      expect(code.text.trimEnd().endsWith('new MyScript()')).toBe(true)
    }
    expect(SKELETONS.rowTransform).toContain('IRowTransform')
    expect(syncNameProblem('clean', paths, scriptManifestPath)).toContain('already exists')
    expect(syncNameProblem('a b', paths, scriptManifestPath)).toContain('Letters')
  })
  it('are drawn with a Test button each, and the form for a new one only for an author', () => {
    const html = panel(true)
    expect(html.match(/data-testid="wsp-script"/g)).toHaveLength(2)
    expect(html).toContain('data-testid="wsp-new-script"')
    const reader = panel(false)
    expect(reader).not.toContain('wsp-new-script')
    expect(reader).toMatch(/data-testid="wsp-script-test"[^>]*disabled|disabled=""[^>]*data-testid="wsp-script-test"/)
  })
  it('says there is none when the folder is empty', () => {
    const html = renderToStaticMarkup(
      <MemoryRouter><QueryClientProvider client={new QueryClient()}><SyncScriptsPanel project="p" id="i" paths={[]} canWrite busy={false} onOpen={() => {}} onCreate={() => {}} /></QueryClientProvider></MemoryRouter>,
    )
    expect(html).toContain('wsp-scripts-none')
  })
})

describe('the result of a script test', () => {
  const ok: ScriptTest = { ok: true, message: 'The script upper-name compiled and ran on generated input.', isolation: 'sandboxed', name: 'upper-name', kind: 'sqlColumnExpression', source: 'generated sample, ANSI quoting', cases: [{ input: 'Name -> Name', output: 'UPPER("Name")', note: null }, { input: 'Id -> Id', output: null, note: 'left as it would have been' }], log: ['hello'], error: null }
  it('shows how it ran, the verdict, each case with its note, and the log', () => {
    const html = renderToStaticMarkup(<ScriptTestView test={ok} />)
    expect(html).toContain('data-ok="true"')
    expect(html).toContain('In the sandbox')
    expect(html).toContain('upper-name compiled and ran: generated sample, ANSI quoting.')
    expect(html.match(/data-testid="wsp-script-case"/g)).toHaveLength(2)
    expect(html).toContain('(none)')
    expect(html).toContain('left as it would have been')
    expect(html).toContain('wsp-script-log')
  })
  it('shows the compiler\'s words when the script did not compile', () => {
    const html = renderToStaticMarkup(<ScriptTestView test={{ ...ok, ok: false, cases: [], log: [], message: "Script 'x' did not compile.", error: "Script 'x' did not compile: (1,1) nope" }} />)
    expect(html).toContain('data-ok="false"')
    expect(html).toContain('did not compile: (1,1) nope')
    expect(html).not.toContain('wsp-script-case')
  })
  it('labels a run without the sandbox, and says why one did not run', () => {
    expect(renderToStaticMarkup(<ScriptTestView test={{ ...ok, isolation: 'unsandboxed-allowed' }} />)).toContain('Unsandboxed (allowed)')
    const refused = renderToStaticMarkup(<ScriptTestView test={{ ...ok, ok: false, isolation: 'refused', cases: [], log: [], message: 'No sandbox answered: set sandbox.missing: allow to run it anyway.' }} />)
    expect(refused).toContain('Not run: no sandbox')
    expect(refused).toContain('sandbox.missing: allow')
  })
  it('asks for 1 to 50 rows, and 5 when the field is empty, zero or not a number', () => {
    expect([testRows('3'), testRows('0'), testRows('500'), testRows('x'), testRows('2.7')]).toEqual([3, 5, 50, 5, 2])
  })
})
