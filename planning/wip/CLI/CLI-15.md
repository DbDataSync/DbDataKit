# CLI-15: Build's references become docs pages

## Built

- `ReferencePages` (in `Shared/src/DbDataKit.Build.Commands`) generates three Markdown pages from Build's catalogs:
  - `diagnostics.md`: a `## DDB-nnn` section for each code of `DiagnosticCatalog`, with its title, severity, explanation, what is supported and the fix.
  - `matrix.md`: each construct of the embedded matrix on each engine, the notes, and the rewrites of `RewriteCatalog`.
  - `dialects.md`: the fields of a profile, the built-in dialects of `DialectProfiles`, and the example.
- `ReferencePages.PageOf(code)` gives the link a client uses, `reference/diagnostics.md#ddb-104`, relative to Build's docs folder.
- `HelpDialects` moved from `DbDataBuild.Cli` into the library, so the generator and `help dialects` read the same fields and example. The command line still prints `help code`, `help matrix` and `help dialects` as before.
- The pages are committed under `DbDataBuild/docs/reference/`. `DbDataBuild/docs/concepts.md` links them under "Interfaces and help".
- New test class `ReferencePagesTests` (DbDataBuild.Tests.Unit), 6 tests:
  - Each committed page must equal what the catalogs generate; `UPDATE_GOLDEN=1` rewrites them, as for `commands.md` and `docs/engine-support.md`.
  - The diagnostics page has one section per code, in code order, and the anchor a link names.
  - The matrix page has every construct and every rewrite.
  - The dialects page has every built-in dialect and every field.

Compiled: `dbdatabuild`, DbDataBuild.Tests.Unit.

Test runs:

| Tests | Passed |
| --- | --- |
| `ReferencePagesTests` | 6/6 (with and without `UPDATE_GOLDEN`) |
| every `check_*.py` except `check_no_wip` | pass |

## Left

- **The Workspace does not link a diagnostic to its page yet.** Build's docs are not served anywhere a browser can open them:
  - The console bundles one docs folder per web package (`Shared/web/console/build/moduleDocs.mjs`, `"dbdatakit": { "docs": ... }`).
  - The Workspace package already registers Sync's docs; no package registers Build's.
  - Bundling also needs an `order.txt` for every page of `DbDataBuild/docs`, and the pictures to follow its rules.

  See proposal 1 below. Once the pages are served:
  - The Workspace's check panels (`Shared/web/workspace/src/pages/CheckPanel.tsx`, `StructuredPanel.tsx` and the `findingLine` of the Build panels) turn a `DDB-` code into a link `/docs/build/reference/diagnostics#ddb-nnn`, or to wherever the pages are served.
  - The "Done when" browser story opens such a link from a build project, in CI.
  
  Nothing of this was started. It needs `npm install` and a browser, which this drafting pass did not run, for lack of disk.
- `help code`, `help matrix` and `help dialects` still print their own text; the pages do not replace them. Their removal is CLI-6's.
- The page text was written with the `product-docs` skill; it has not been reviewed by the owner.
- The explanation of the contract guard's diagnostic in `DiagnosticCatalog` named a plan ("plan 21, CH06"), which the generated page would have published; the reference was removed from the catalog text.

## Defaults taken (each awaiting the owner)

1. **The pages are committed and kept current by a golden test, like `commands.md`.** The docs build does not generate them. Example: a new code DDB-470 is added to `DiagnosticCatalog`. `ReferencePagesTests` fails, naming `docs/reference/diagnostics.md`, until someone runs it with `UPDATE_GOLDEN=1` and commits the page. The alternative is to generate them when the console bundles the docs. That needs the .NET build inside the web build.
2. **The pages live in `DbDataBuild/docs/reference/`.** When `dbdatabuild` goes (CLI-6), Build's docs folder may move; the pages move with it.
3. **One page for all the diagnostic codes, with a section per code.** The alternative is one page per code. Example: the Workspace links DDB-104 to `diagnostics.md#ddb-104`. One page keeps the index short. One page per code would let a reader find a code by file name.
4. **Proposal for serving the pages:** register Build's docs in the console's bundle under the id `build`, so a link is `/docs/build/reference/diagnostics#ddb-104` (not built). This needs:
   - `moduleDocs.mjs` to accept more than one docs entry per package, or a package of Build's own;
   - an `order.txt` in `DbDataBuild/docs`;
   - subfolders, since today only top-level `*.md` pages are bundled.
