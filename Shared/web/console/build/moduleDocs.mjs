// The docs of every module the console hosts, generated for the console to serve. A module registers its docs in its own package.json, one folder or several:
//
//   "dbdatakit": { "docs": { "id": "sync", "title": "DbDataSync", "dir": "../../../DbDataSync/docs" } }
//   "dbdatakit": { "docs": [{ "id": "sync", ... }, { "id": "build", "title": "DbDataBuild", "dir": "../../../DbDataBuild/docs" }] }
//
// `dir` is the module's docs folder (relative to the package). The pages are listed in `order.txt` there, one `slug: Title` a line, in the order of the index. A slug is the file's path below
// the folder without `.md`: `concepts` is `concepts.md`, `reference/diagnostics` is `reference/diagnostics.md`. A subfolder is part of the docs when the ordering file lists a page in it,
// and then every `*.md` in it must be listed, as every `*.md` at the top must; a subfolder no line names (notes, research) is left out.
//
// The pictures are the ones the pages show, written as a path to `screenshots/<folder>/<file>` next to the docs folder: `../screenshots/...` from a page at the top,
// `../../screenshots/...` from a page one folder down. Nothing is committed twice: the folder is the only copy, and this writes what the console serves:
//
//   docs/index.json                       every module: [{ id, title }]
//   docs/<id>/manifest.json               { id, title, pages: [{ slug, title }] } in order
//   docs/<id>/<slug>.md                   a page (`docs/build/reference/diagnostics.md`)
//   docs/<id>/assets/screenshots/...      a picture a page shows
//
// A folder and its ordering file that disagree, a slug that is not a path of lower-case words, a picture that is not there, or an id used twice fails the build with a message naming the
// module: a page nobody can reach, or a broken image nobody finds out about until a reader does, does not reach a release.
import fs from 'node:fs'
import path from 'node:path'

// `../` as many times as the page is deep, plus one, then the picture: the path from the page to the screenshots folder beside the docs folder.
const PICTURE = /^((?:\.\.\/)+)(screenshots\/[a-z0-9-]+\/[A-Za-z0-9._-]+\.(?:png|jpe?g|gif|webp))$/i
const SLUG = /^[a-z0-9][a-z0-9-]*(?:\/[a-z0-9][a-z0-9-]*)*$/
const ID = /^[a-z][a-z0-9-]*$/

/** The lines of an ordering file as pages; blank lines and `#` comments are skipped. A line without a title takes its slug as one. */
export function readOrder(text) {
  return text.split(/\r?\n/)
    .map((line) => line.trim())
    .filter((line) => line && !line.startsWith('#'))
    .map((line) => {
      const colon = line.indexOf(':')
      return colon < 0 ? { slug: line, title: line } : { slug: line.slice(0, colon).trim(), title: line.slice(colon + 1).trim() }
    })
}

/**
 * One module's generated files, as a map from path (below `docs/`) to text or bytes, and the problems found (empty when the module's docs are sound).
 * @param {{ id: string, title: string, dir: string, order?: string }} module `dir` absolute
 */
export function generateModuleDocs(module) {
  const problems = []
  const files = new Map()
  const { id, title, dir } = module
  if (!ID.test(id)) problems.push(`${id}: a module id is lower-case letters, digits and hyphens`)
  if (!fs.existsSync(dir)) return { files, problems: [...problems, `${id}: the docs folder ${dir} does not exist`], pages: [] }

  const orderFile = path.join(dir, module.order ?? 'order.txt')
  if (!fs.existsSync(orderFile)) return { files, problems: [...problems, `${id}: ${orderFile} is missing; it lists the pages in the order of the index, one "slug: Title" a line`], pages: [] }
  const order = path.basename(orderFile)
  const pages = readOrder(fs.readFileSync(orderFile, 'utf8'))
  for (const page of pages) if (!SLUG.test(page.slug)) problems.push(`${id}: ${page.slug} in ${order} is not a page's path: lower-case letters, digits and hyphens, folders separated by /`)

  // The top folder and every subfolder the ordering file names a page in; each `*.md` in them is a page that must be listed.
  const folders = new Set([''])
  for (const page of pages.filter((p) => SLUG.test(p.slug) && p.slug.includes('/'))) folders.add(page.slug.slice(0, page.slug.lastIndexOf('/')))
  const onDisk = [...folders].flatMap((folder) => {
    const full = path.join(dir, folder)
    if (!fs.existsSync(full) || !fs.statSync(full).isDirectory()) return []
    return fs.readdirSync(full).filter((name) => name.endsWith('.md')).map((name) => (folder ? `${folder}/` : '') + name.slice(0, -3))
  }).sort()

  const slugs = pages.map((p) => p.slug)
  for (const slug of new Set(slugs.filter((s, i) => slugs.indexOf(s) !== i))) problems.push(`${id}: ${slug} is listed twice in ${order}`)
  for (const slug of onDisk.filter((s) => !slugs.includes(s))) problems.push(`${id}: ${slug}.md is not listed in ${order}, so nobody could reach it`)
  for (const slug of slugs.filter((s) => SLUG.test(s) && !onDisk.includes(s))) problems.push(`${id}: ${order} lists ${slug}, which has no ${slug}.md`)
  for (const page of pages) if (!page.title) problems.push(`${id}: ${page.slug} has no title in ${order}`)

  const pictures = new Set()
  for (const page of pages.filter((p) => onDisk.includes(p.slug))) {
    const text = fs.readFileSync(path.join(dir, `${page.slug}.md`), 'utf8')
    files.set(`${id}/${page.slug}.md`, text)
    const up = '../'.repeat(page.slug.split('/').length)
    // A picture written any other way (an address, a path outside the screenshots folder, the wrong number of `../` for the page's folder) would show as nothing in the viewer, so it is named here.
    for (const match of text.matchAll(/!\[[^\]]*\]\(([^)\s]+)\)/g)) {
      if (/^https?:/i.test(match[1])) continue
      const picture = PICTURE.exec(match[1])
      if (picture && picture[1] === up) pictures.add(picture[2])
      else problems.push(`${id}: ${page.slug}.md shows ${match[1]}, which is not a picture under ${up}screenshots/`)
    }
  }
  for (const picture of [...pictures].sort()) {
    const file = path.resolve(dir, '..', picture)
    if (!fs.existsSync(file)) problems.push(`${id}: a page shows ../${picture}, which is not there`)
    else files.set(`${id}/assets/${picture}`, fs.readFileSync(file))
  }

  files.set(`${id}/manifest.json`, JSON.stringify({ id, title, pages }, null, 2) + '\n')
  return { files, problems, pages }
}

/** Every module under `webRoot` whose package.json registers docs (one entry or a list of them): `{ id, title, dir }` with `dir` absolute. A package that hosts several products' screens registers each one's docs. */
export function discoverModules(webRoot) {
  const modules = []
  for (const entry of fs.readdirSync(webRoot, { withFileTypes: true })) {
    if (!entry.isDirectory() || entry.name === 'node_modules') continue
    const manifest = path.join(webRoot, entry.name, 'package.json')
    if (!fs.existsSync(manifest)) continue
    const docs = JSON.parse(fs.readFileSync(manifest, 'utf8')).dbdatakit?.docs
    for (const one of docs === undefined ? [] : Array.isArray(docs) ? docs : [docs])
      modules.push({ id: one.id, title: one.title, dir: path.resolve(webRoot, entry.name, one.dir), order: one.order, package: entry.name })
  }
  return modules.sort((a, b) => a.id.localeCompare(b.id))
}

/** All the docs of the modules under `webRoot`, with every problem found. */
export function generateAllDocs(webRoot) {
  const files = new Map()
  const problems = []
  const modules = discoverModules(webRoot)
  const ids = modules.map((m) => m.id)
  for (const id of new Set(ids.filter((s, i) => ids.indexOf(s) !== i))) problems.push(`the docs id ${id} is registered by more than one package`)
  for (const module of modules) {
    const generated = generateModuleDocs(module)
    problems.push(...generated.problems)
    for (const [file, content] of generated.files) files.set(file, content)
  }
  files.set('index.json', JSON.stringify(modules.map(({ id, title }) => ({ id, title })), null, 2) + '\n')
  return { files, problems }
}
