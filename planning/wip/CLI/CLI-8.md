# CLI-8 (work in progress)

Built so far: nothing yet.

Plan:
- NuGet restore through a handler the caller gives (`PackageResolverOptions.HttpHandler`), the Workspace's outbound gate's `nuget.restore`.
- The integration kind builds in process with `CsxPackageBuilder`; the task check reads the compilation's symbols, so no author code runs.
- A compiled project is compiled in process with Roslyn from its `.cs` files and exact `PackageReference`s; a project needing MSBuild is refused (proposal).
- Tests: question to the owner (proposal): Runner test run (heavy) or refused until SANDBOX-6.
- Sync's restore of a draft's libraries and the Libraries tab installs take the same handler.
