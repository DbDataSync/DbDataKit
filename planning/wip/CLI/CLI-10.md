# CLI-10 (work in progress)

Built: the engine's namespaces in `Shared/src/DbDataKit.Build.*` are `DbDataKit.Build.*` (`DbDataBuild.Cli` of the Commands library is
`DbDataKit.Build.Commands`, its `Runner` folder `DbDataKit.Build.Commands.Runner`); callers in DbDataBuild's program and tests and the Workspace
updated; `EngineNamespaceTests` fails when a type of the engine is in a `DbDataBuild` namespace; the unused `ProductInfo.NamespacePrefix` is deleted;
DESIGN.md's naming row and solution layout, and the docs that name the engine's namespaces, follow.

Choices: Arrow's `Schema` is written `Apache.Arrow.Schema` in the engine, since `DbDataKit.Schema` is a namespace the name now meets first.

Left: Build's unit tests, checks, the PR.
