import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { parseYaml } from '@dbdatakit/shell'
import { editorKindOf } from '../editors'
import { NEW_DOWNLOADED_DEPENDENCIES, classNameOf, downloadedDependenciesOf, integrationFilesOf, newTaskFiles, taskNameProblem, tasksOf } from '../integrationSchemas'
import { languageOf } from '../model'
import type { LiveCheck } from '../useLiveCheck'
import { DownloadedDependenciesEditor, IntegrationManifestEditor, IntegrationSetPanel } from './IntegrationPanel'

const idle: LiveCheck = { diagnostics: [], checkedText: null, running: false, failed: null }
const manifest = [
  'schema: package/1', 'name: orders-pull', 'launch: { kind: assembly, assembly: bin/orders-pull.dll }', 'tasks:',
  '  - name: pull', '    entry: { type: Integration.Pull }', '    schedule: { cron: "0 2 * * *" }', '    connections: [ { name: shop, kind: http } ]',
  '  - name: hello', '    entry: { type: Integration.Hello }', '    triggers:', '      - manual: true', '',
].join('\n')
const paths = ['package.yaml', 'src/pull.csx', 'src/hello.csx', 'tests/hello.csx', 'README.md', '.gitignore']

describe('which editor a file of an integration project gets', () => {
  it('gives the manifest the form and everything else the code editor', () => {
    expect(editorKindOf('integration', 'package.yaml')).toBe('integration-manifest')
    expect(editorKindOf('integration', 'src/pull.csx')).toBeNull()
    expect(editorKindOf('integration', 'files/data.yaml')).toBeNull()
    expect(editorKindOf('build', 'package.yaml')).toBeNull()
    expect(editorKindOf('integration', 'downloaded-dependencies.yaml')).toBe('downloaded-dependencies')
    expect(editorKindOf('build', 'downloaded-dependencies.yaml')).toBeNull()
  })
  it('colours a csx file as C#', () => {
    expect(languageOf('src/pull.csx')).toBe('csharp')
  })
})

describe('the integration at a glance', () => {
  it('sorts the files into code, tests and the rest', () => {
    expect(integrationFilesOf(paths)).toEqual({ code: ['src/hello.csx', 'src/pull.csx'], tests: ['tests/hello.csx'], other: ['package.yaml', 'README.md', '.gitignore'] })
  })
  it('lists the tasks of the manifest with how each starts and how many slots it has', () => {
    expect(tasksOf(manifest)).toEqual([{ name: 'pull', when: 'cron 0 2 * * *', slots: 1 }, { name: 'hello', when: '1 trigger', slots: 0 }])
    expect(tasksOf('name: [')).toEqual([])
    expect(tasksOf('schema: package/1\nname: x\n')).toEqual([])
  })
  it('refuses a task name that is taken or is not a name', () => {
    expect(taskNameProblem('', ['pull'])).toBeNull()
    expect(taskNameProblem('pull', ['pull'])).toContain('already exists')
    expect(taskNameProblem('Pull It', ['pull'])).toContain('Lower-case')
    expect(taskNameProblem('push-orders', ['pull'])).toBeNull()
  })
  it('names the class of a task in C#', () => {
    expect(classNameOf('pull-orders')).toBe('PullOrders')
    expect(classNameOf('1st')).toBe('Task1st')
  })
  it('adds a task as the manifest entry, a job class and a test, and the manifest still reads', () => {
    const [m, job, test] = newTaskFiles(manifest, 'push-orders')
    expect([m.path, job.path, test.path]).toEqual(['package.yaml', 'src/push-orders.csx', 'tests/push-orders.csx'])
    expect(parseYaml(m.text).errors).toEqual([])
    expect(tasksOf(m.text).map((t) => t.name)).toEqual(['pull', 'hello', 'push-orders'])
    expect(m.text).toContain('Integration.PushOrders')
    expect(m.text).toContain('schema: package/1')
    expect(job.text).toContain('[RunnerTask("push-orders")]')
    expect(job.text).toContain('class PushOrders : RunnerJob<NoInput, NoProgress, NoSlots>')
    expect(test.text).toContain('RunSimulator<Integration.PushOrders>')
  })
  it('draws tasks, code and tests, each opening its file, and the forms only for an author', () => {
    const html = renderToStaticMarkup(<IntegrationSetPanel manifest={manifest} paths={paths} canWrite busy={false} onOpen={() => {}} onCreate={() => {}} onBuild={() => {}} building={false} />)
    expect(html.match(/data-testid="wsp-int-task"/g)).toHaveLength(2)
    expect(html.match(/data-testid="wsp-int-code"/g)).toHaveLength(2)
    expect(html.match(/data-testid="wsp-int-test"/g)).toHaveLength(1)
    expect(html).toContain('cron 0 2 * * *')
    expect(html).toContain('data-testid="wsp-new-task"')
    expect(html).toContain('data-testid="wsp-int-build"')
    const reader = renderToStaticMarkup(<IntegrationSetPanel manifest={manifest} paths={paths} canWrite={false} busy={false} onOpen={() => {}} onCreate={() => {}} onBuild={() => {}} building={false} />)
    expect(reader).not.toContain('wsp-new-task')
    expect(reader).toContain('disabled=""')
  })
  it('counts the errors of each file from the findings of the check, not those of a warning', () => {
    const html = renderToStaticMarkup(<IntegrationSetPanel manifest={manifest} paths={paths} canWrite busy={false} onOpen={() => {}} onCreate={() => {}} onBuild={() => {}} building={false}
      findings={[{ severity: 'error', code: 'DBD-INT-CS1002', message: '; expected', file: 'src/pull.csx', line: 3 }, { severity: 'warning', code: 'DBD-INT-CS8618', message: 'n', file: 'src/hello.csx', line: 1 }]} />)
    expect(html).toMatch(/data-path="src\/pull.csx" data-errors="1"/)
    expect(html).toMatch(/data-path="src\/hello.csx" data-errors="0"/)
    expect(html).toContain('1 to fix')
  })
  it('says so when the manifest cannot be read, and offers no new task then', () => {
    const html = renderToStaticMarkup(<IntegrationSetPanel manifest={null} paths={paths} canWrite busy={false} onOpen={() => {}} onCreate={() => {}} onBuild={() => {}} building={false} />)
    expect(html).toContain('The manifest could not be read.')
    expect(html).toMatch(/disabled=""[^>]*data-testid="wsp-new-task-go"/)
  })
  it('builds the package, and runs the tests only for an author of a draft that has some', () => {
    const html = renderToStaticMarkup(<IntegrationSetPanel manifest={manifest} paths={paths} canWrite busy={false} onOpen={() => {}} onCreate={() => {}} onBuild={() => {}} building onRunTests={() => {}} testing={false} />)
    expect(html).toContain('Starting...')
    expect(html).toMatch(/<button type="button" class="btn" data-testid="wsp-int-run-tests">Run the tests</)
    const reader = renderToStaticMarkup(<IntegrationSetPanel manifest={manifest} paths={paths} canWrite={false} busy={false} onOpen={() => {}} onCreate={() => {}} onBuild={() => {}} building={false} onRunTests={() => {}} />)
    expect(reader).toMatch(/disabled=""[^>]*data-testid="wsp-int-run-tests"/)
    const none = renderToStaticMarkup(<IntegrationSetPanel manifest={manifest} paths={['package.yaml', 'src/pull.csx']} canWrite busy={false} onOpen={() => {}} onCreate={() => {}} onBuild={() => {}} building={false} onRunTests={() => {}} />)
    expect(none).toMatch(/disabled=""[^>]*data-testid="wsp-int-run-tests"/)
  })
  it('shows each test\'s outcome and labels a run without the sandbox', () => {
    const run = { ok: false, message: '1 of 2 tests passed.', isolation: 'unsandboxed-allowed' as const, diagnostics: [],
      tests: [{ file: 'tests/hello.csx', passed: true, message: null, milliseconds: 12 }, { file: 'tests/pull.csx', passed: false, message: 'expected 3 rows', milliseconds: 40 }] }
    const html = renderToStaticMarkup(<IntegrationSetPanel manifest={manifest} paths={paths} canWrite busy={false} onOpen={() => {}} onCreate={() => {}} onBuild={() => {}} building={false} onRunTests={() => {}} testRun={run} />)
    expect(html).toContain('data-isolation="unsandboxed-allowed"')
    expect(html).toContain('Unsandboxed (allowed)')
    expect(html).toMatch(/data-file="tests\/hello.csx" data-passed="true"/)
    expect(html).toMatch(/data-file="tests\/pull.csx" data-passed="false"/)
    expect(html).toContain('expected 3 rows')
  })
  it('says why nothing ran when no sandbox answers', () => {
    const run = { ok: false, message: 'To run author code without a sandbox, set `sandbox.missing: allow`.', isolation: 'refused' as const, tests: [], diagnostics: [] }
    const html = renderToStaticMarkup(<IntegrationSetPanel manifest={manifest} paths={paths} canWrite busy={false} onOpen={() => {}} onCreate={() => {}} onBuild={() => {}} building={false} onRunTests={() => {}} testRun={run} />)
    expect(html).toContain('Not run: no sandbox')
    expect(html).toContain('sandbox.missing: allow')
  })
})

describe('the manifest as a form', () => {
  it('draws the form from the schema, with the slots note, and the YAML under its own tab', () => {
    const html = renderToStaticMarkup(<IntegrationManifestEditor path="package.yaml" text={manifest} onText={() => {}} readOnly={false} live={idle} />)
    expect(html).toContain('data-testid="wsp-form"')
    expect(html).toContain('data-testid="form-field-name"')
    expect(html).toContain('wsp-int-slots-note')
    expect(html).toContain('dbdatakit:&lt;service&gt;:&lt;kind&gt;:&lt;name&gt;')
    expect(html).toContain('data-testid="wsp-mode-yaml"')
  })
  it('shows the findings of the check about the manifest with their lines', () => {
    const live: LiveCheck = { diagnostics: [{ severity: 'error', code: 'DBD-INT-TASK', message: "package.yaml lists the task 'x' and no job class has it.", file: 'package.yaml', line: 5 }], checkedText: manifest, running: false, failed: null }
    const html = renderToStaticMarkup(<IntegrationManifestEditor path="package.yaml" text={manifest} onText={() => {}} readOnly={false} live={live} />)
    expect(html).toContain('DBD-INT-TASK')
    expect(html).toContain('line 5')
  })
})

const downloads = [
  'schema: downloaded-dependencies/1', 'dependencies:',
  '  - name: fontconfig', '    url: https://example.org/fontconfig-linux-x64.tar.gz', `    sha256: ${'a'.repeat(64)}`, '    platform: linux-x64', '    source_path: usr/lib',
  '  - name: fonts', '    file: vendor/fonts.zip', '    target_path: bin/fonts/', '',
].join('\n')

describe('the downloaded dependencies of an integration', () => {
  it('lists each dependency with where it comes from, its platform and the folder its files go to', () => {
    expect(downloadedDependenciesOf(downloads)).toEqual([
      { name: 'fontconfig', from: 'https://example.org/fontconfig-linux-x64.tar.gz', platform: 'linux-x64', target: 'bin/' },
      { name: 'fonts', from: 'vendor/fonts.zip', platform: null, target: 'bin/fonts/' },
    ])
    expect(downloadedDependenciesOf('dependencies: [')).toEqual([])
  })
  it('starts a new file that reads as downloaded-dependencies/1 with one dependency to fill in', () => {
    expect(parseYaml(NEW_DOWNLOADED_DEPENDENCIES).errors).toEqual([])
    expect(NEW_DOWNLOADED_DEPENDENCIES).toMatch(/^schema: downloaded-dependencies\/1\n/)
    expect(downloadedDependenciesOf(NEW_DOWNLOADED_DEPENDENCIES).map((a) => a.name)).toEqual(['my-library'])
  })
  it('shows the dependencies on the panel, opening the file, and offers the file to an author of a project without one', () => {
    const html = renderToStaticMarkup(<IntegrationSetPanel manifest={manifest} downloads={downloads} paths={[...paths, 'downloaded-dependencies.yaml']} canWrite busy={false} onOpen={() => {}} onCreate={() => {}} onBuild={() => {}} building={false} />)
    expect(html).toContain('data-testid="wsp-int-downloads-open"')
    expect(html.match(/data-testid="wsp-int-download"/g)).toHaveLength(2)
    expect(html).toContain(', for linux-x64, into bin/')
    expect(html).toContain('vendor/fonts.zip, for every platform, into bin/fonts/')
    expect(html).not.toContain('wsp-int-add-downloads')
    const none = renderToStaticMarkup(<IntegrationSetPanel manifest={manifest} paths={paths} canWrite busy={false} onOpen={() => {}} onCreate={() => {}} onBuild={() => {}} building={false} />)
    expect(none).toContain('data-testid="wsp-int-no-downloads"')
    expect(none).toContain('data-testid="wsp-int-add-downloads"')
    const reader = renderToStaticMarkup(<IntegrationSetPanel manifest={manifest} paths={paths} canWrite={false} busy={false} onOpen={() => {}} onCreate={() => {}} onBuild={() => {}} building={false} />)
    expect(reader).not.toContain('wsp-int-add-downloads')
  })
  it('draws downloaded-dependencies.yaml as a form from its schema, with the note on hashes, and shows the check\'s findings at their lines', () => {
    const live: LiveCheck = { diagnostics: [{ severity: 'error', code: 'DBD-INT-DOWNLOAD', message: 'The downloaded dependency fontconfig has the SHA-256 b..., and downloaded-dependencies.yaml says a...', file: 'downloaded-dependencies.yaml', line: 3 }], checkedText: downloads, running: false, failed: null }
    const html = renderToStaticMarkup(<DownloadedDependenciesEditor path="downloaded-dependencies.yaml" text={downloads} onText={() => {}} readOnly={false} live={live} />)
    expect(html).toContain('data-testid="wsp-form"')
    expect(html).toContain('wsp-int-downloads-note')
    expect(html).toContain('outbound list')
    expect(html).toContain('target_path')
    expect(html).toContain('DBD-INT-DOWNLOAD')
    expect(html).toContain('line 3')
    expect(html).toContain('data-testid="wsp-mode-yaml"')
  })
})
