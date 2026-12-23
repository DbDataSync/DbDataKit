# WORKSPACEISOLATION: the Workspace service calls no other service and holds no login to a data system
<!-- reviewed: 2026-11-20 -->

## Goal

The Workspace service is called only by the control service. It calls only package sources (NuGet, npm) and git remotes, and the only credentials it
holds are theirs: it never holds a login to a data system. It runs code from a project only in the sandbox (SANDBOX); until that is built, it does not
run code from a project at all. It builds and checks projects. The control service pulls the built package from it and deploys it to a Runner or
Gateway as the person. Runs, binding tests, catalog reads and development logins go through the control service (`docs/architecture.md`, "Who calls
whom" and "Planned architecture changes").

## What exists today

- The Workspace service never calls a Runner or a Gateway and does not hold a publisher key. The console deploys a build, runs its tasks, tests its
  bindings and reads a Gateway's catalog as the person (`DbDataKit.Deploy`); the Workspace's former routes for these are gone (unknown routes, 404; the console's calls: `docs/publishing.md`, "Deploying a build from the control service").
- For an integration project it starts the Runner's program `dbdatakit-runner` (`package build`, `package test`) and the .NET SDK's `dotnet`
  (`publish` of a compiled integration) as child programs; their NuGet restores leave from the child process, outside the Workspace's outbound list.
  In the Workspace's container neither is found (the Runner's program is in the image but not beside the Workspace's or on its `PATH`, and the image
  has no .NET SDK), so an integration project cannot be built or tested there until CLI-8. An app build's Bun runs as a sandboxed run, or as a child
  process when `sandbox.missing` is `allow`. Build and Sync run in the Workspace's own process (`InProcessBuildEngine`, Sync's libraries).
- A sync draft's script is tested on a Runner (the set's task `script-test`); `POST .../script-test` is gone (404). For now: SANDBOX-6 moves the
  test into the Workspace's sandbox.

## What is kept

Code that does useful work in today's publish path is kept and moved into shared libraries (`Shared/src/DbDataKit.*`), where the control service uses
it. Only the parts that make the Workspace service call another service are removed. Known so far:

- **Building a package**: each kind's package output, the manifest and the files by SHA-256, and a kind's validators: a build fails on an error they
  find, and the build record says that the build passed them, with their findings. This stays on the Workspace service.
- **Checks and validation before a publish**: the package's manifest, the formats and versions, the kind's route to the target's product, the checks of
  slots and bindings, data source adoption, and `preflight` on the Runner. These run where the deploy is decided, in the control service, which never
  starts `dbdatabuild` or `dbdatasync`.
- **The shared publish API's client and signing**: `DefinitionsClient`, `PublishArtifacts` and `DefinitionSigning`.
- **The calls to a Runner or Gateway**: run a staged or served task, a run's result, a binding test, lineage, and the catalog read.
- **The target is checked** by its suite certificate (TRUST).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| WORKSPACEISOLATION-10 | Docs: the Planned entries in `docs/architecture.md` become descriptions of what is built (the Workspace service calls no other service, holds only the credentials of git remotes and package sources, and never a login to a data system); `docs/apps.md`, `docs/authoring-parity.md`, `docs/authoring-metadata.md` and the Workspace README follow. Where a project's code runs is left to SANDBOX | none | S | the owner approves the text |

## Where each part went

The list of every route, class, member and child program of the Workspace's publish, run, check and catalog paths, and where each went (kept,
moved to `DbDataKit.Deploy` or removed), with what the control service's deploy uses, is in this file at commit 18a07bfa1
(`git show 18a07bfa1:planning/WORKSPACEISOLATION.md`, "Where each part goes (the list)"); WORKSPACEISOLATION-10 writes what is still true of it
into the docs.

## Needs from other subjects

- PUBLISHING-3: the approver's signature for trusted code, added to what the control service signs.
- PUBLISHING-1: an app version as a manifest and files by hash on the shared publish API, so the control service signs it over its build record and the
  Gateway keeps the record, as it does for the other kinds.
- CLI-8: the Workspace stops starting `dbdatakit-runner`.
- The Workspace's outbound list is kept in its state and edited on the Workspace's Workspaces page (`OutboundList`) and with
  `dbdatakit-workspace outbound set` (`GroupOutboundList`, built). When CLI-8 restores an integration's packages in the Workspace's process, its NuGet client takes the gate's handler
  (`OutboundGate.CreateHttpHandler("nuget.restore")`), so the restore follows the list.

## Shared areas touched

`DbDataKit.Authoring.Server`, the control service's host, the Workspace screens (`Shared/web/workspace`), `DbDataKit.State.Api` (the publish client
and signing), `docs/ui-editors.md` (the Publisher keys screen goes).
