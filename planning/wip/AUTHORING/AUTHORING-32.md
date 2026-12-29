# AUTHORING-32 work in progress

Built so far: the registry is the one list of kinds (the state keeps any name); a kind declares its files' forms (`FileSchemas`, `Schemas`),
served by `GET /api/v1/project-kinds`; the Gateway definition route (`ProjectPublishRoute.GatewayDefinition`, `ProjectDefinitionFolder`),
listed by `BuildContents` and sent by `ArtifactDeploy`; the console reads the route's definition kind.

Left: the web editor of a kind's served forms; the docs (the recipe in DbDataWorkspace/README.md, docs/publishing.md); release notes; tests.
