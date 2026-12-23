# CLI-8 (work in progress)

Built:
- NuGet restore through a handler the caller gives (`PackageResolverOptions.HttpHandler`); the Workspace passes its outbound gate's `nuget.restore` handler to the integration build, a sync draft's build restore and the Libraries tab's installs.
- The integration kind builds in process with `CsxPackageBuilder`; the task check reads the compilation's symbols, so no author code runs.
- A compiled project is compiled in process from its `.csproj` (`CompiledProjectFile`) and `.cs` files; MSBuild-only content and Directory.Build files are refused.
- The build does not run tests; result and panel say why (CLI-P35, A built).
- Docs: docs/integrations.md, DbDataWorkspace/README.md and CLAUDE.md, release note.

CLI-P35 answered by the owner: A (recorded; docs/integrations.md describes it).
Open: CLI-P36 awaits the owner; the PR waits for its answer. When answered: write it into docs/integrations.md, remove the proposal, remove the CLI-8 row and clear SANDBOX's references to CLI-8, delete this file.
