# CLI-12 (work in progress)

Built so far: `ConnectionCapture.GatherFromCacheAsync` (the mapped models compared with the tables a catalog cache describes, no connection opened),
`LoadCache` and `CacheCannotDescribe` shared with `project import --from-cache`; `project update` and `project model update` take the cache in
`ProjectCommands` and `IBuildEngine` (`cache`), with no flag added to the command line.

Left: the Workspace test, docs (DESIGN.md 9.4.3, docs/authoring-metadata.md), the subject row.
