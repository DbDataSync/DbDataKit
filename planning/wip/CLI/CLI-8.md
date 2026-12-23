# CLI-8 (work in progress)

Built:
- NuGet restore through a handler the caller gives (`PackageResolverOptions.HttpHandler`); the Workspace passes its outbound gate's `nuget.restore` handler to the integration build, a sync draft's build restore and the Libraries tab's installs.
- The integration kind builds in process with `CsxPackageBuilder`; the task check reads the compilation's symbols, so no author code runs.
- A compiled project is compiled in process from its `.csproj` (`CompiledProjectFile`) and `.cs` files; MSBuild-only content and Directory.Build files are refused.
- The build does not run tests; result and panel say why (CLI-P35, A built).
- Docs: docs/integrations.md, DbDataWorkspace/README.md and CLAUDE.md, release note.

Open: CLI-P35 and CLI-P36 await the owner; the PR waits for their answers. When answered: write the answers into docs/integrations.md, remove the proposals, remove or rewrite the CLI-8 row and SANDBOX's references, delete this file.
