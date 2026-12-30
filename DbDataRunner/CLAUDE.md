# Working in DbDataRunner

The runner host (`dbdatakit-runner`): its open work is [planning/RUNNER.md](../planning/RUNNER.md). It is a server on plan 13's shape (the same shape as DbDataStore): HTTPS with the suite certificates, the console's token checked by the trust policy, a management API, a state
database, `server`, `cert`, `state` and `health` nouns from the shared libraries. What it adds is the runner itself. **The engine is a library**, `DbDataKit.Runner` (artifact cache, executor, scheduler loop), because the console hosts a copy
of it too (plan 28 section 6a): keep the engine there and only the host here. Do not copy shared code into this product.

| File | What |
| --- | --- |
| `RunnerCli.cs` | the command line: the router, `server run`, the local verbs (`runs list`, `tasks ...`, `package install`) |
| `RunnerServer.cs` | the web host: Kestrel, the suite certificate, the token check, the management API, the engine as a hosted service |
| `RunnerApi.cs` (now in `DbDataKit.Runner.Api`) | the management API (`/api/v1/status`, `/runs`, `/tasks/.../run|pause|resume`) and its roles |
| `RunnerEngine.cs` | the hosted service, a thin wrapper over `RunnerHost` (`DbDataKit.Runner`, which the console hosts too): task host, protocol socket, executor, scheduler, the staging follower (`DbDataKit.Runner.Staging`), instance registration and heartbeat, graceful stop |
| `RunnerGroupApi.cs` (in `DbDataKit.Runner.Api`), `RunnerLabelVerbs.cs` | the group view (`/api/v1/instances`) and `label add|remove|list` |
| `RunnerWebhooks.cs` | `POST /api/v1/webhooks/{package}/{channel}/{source}`: a trusted client or an HMAC signature, the body into the inbox, audited without the body |
| `RunnerControl.cs` (in `DbDataKit.Runner`) | run now, pause, resume and their audit, shared by the API and the command line |
| `RunnerPackages.cs` (the kind: `DbDataKit.Runner`; `RunnerPackageInstaller`: `DbDataKit.Runner.Api`) | the `integration` kind (its validator, slots from the manifest) and `package install`, the development path over `RunnerPublishing` |
| `RunnerPublishing.cs` (in `DbDataKit.Runner.Api`) | the publish service layer (artifact upload, publish, activate, switch, rollback, retire, bind, reads, the projection rebuild, the audit); the API and `package install` both call it |
| `RunnerConnectionCopyApi.cs`, `RunnerConnectionService.cs` (in `DbDataKit.Runner.Api`) | the connections the console hands the runner (`/api/v1/connection-copies`; plan 27a IX23): definition and secret references in `connection_copy`, never a value; `RunnerSlotResolver` resolves `http` slots from the copy; a file in the runner's own `connections/` folder wins |
| `RunnerPublishApi.cs` (in `DbDataKit.Runner.Api`: read and life-cycle calls take any caller, the upload, publish, bind and set calls are token-only) | the publish API (`/api/v1/artifacts`, `/definitions/integration`, `/definitions/agent`, `/definitions/skill`, `/bindings`, `/settings`) and who may call what |
| (moved to the shared library `DbDataKit.Runner.Client`, plan 28c E07) | the client side: HEAD then upload, then publish, through a link the console's control service gives it (the API tests publish through it; the program has no `package publish`, `package pair` or `package promote`) |
| `RunnerContracts.cs` (in `DbDataKit.Runner`), `RunnerSignatures.cs` (in `DbDataKit.Runner.Api`) | the .NET, `DbDataKit.Jobs` and protocol contracts and the newer `package/1` keys (`launch.runtime`, `runtime`) a publish and staging are checked against; the signature seam (`IVersionSignatureVerifier`, not built) |
| `RunnerState.cs`, `RunnerSettings.cs` | the modules the state is built from and how it is opened; the directory, the listen address, the channels |
| `RunnerTaskHost.cs` (in `DbDataKit.Runner`) | finds the task host beside the program |
| `RunnerMetadataApi.cs` (in `DbDataKit.Runner.Api`), `BuiltInPackages.cs` (in `DbDataKit.Runner`), `DbDataKit.Runner.Metadata` | the built-in package `dbdatakit-metadata` (`discover`, `describe`): its route, its manifest, its jobs; the server's targets publish it into `builtin/dbdatakit-metadata/` beside the program |
| `RunnerAgentsApi.cs` (in `DbDataKit.Runner.Api`), `AgentsPackage.cs` (in `DbDataKit.Runner.Abstractions`), `DbDataKit.Runner.Agents` | the built-in package `dbdatakit-agents` (`evaluate`): its routes (`/api/v1/agents/{name}/evaluate`, `/evaluations`), its names, its job; the server's targets publish it into `builtin/dbdatakit-agents/` |
| `RunnerCert.cs` | the `cert` noun |

## Rules

- **Publishing.** A publisher may only change the packages it created (`OwnerScope`; the owner is kept in the group's settings); activation, switch, rollback, retire and `require_signatures` are an administrator's; every change and every refusal is audited, never with file content. Whatever changes what a channel serves rebuilds that package's task projection in `RunnerPublishing`, never elsewhere.
- **Staging and activation.** The default mode of the `integration` kind is `stage`; a staged version is prepared by every instance (`StagingFollower` in `DbDataKit.Runner`, hosted by `RunnerEngine`) and activates by itself when all live instances are ready and its progress migration loses nothing. Activate, switch and rollback go through `PackageActivator` (via `RunnerPublishing`), never straight to the definition publisher: they hold new runs, wait for the runs in flight and move the pointer, the progress and the projection in one transaction. An activation that would lose progress needs `confirm_losses: true` with the list echoed in `losses`; one that goes ahead although an instance failed needs `anyway: true` (audited). `package install` is the development path and serves at once. `RunnerSettings.Staging` off is for tests of the manual API.
- **Roles.** Reading is for a viewer, starting, pausing and resuming for an operator (an administrator is one). Every act that changes a task goes through `RunnerControl`, so it is audited the same way from the API and the command line; a refused one is audited too. Audit details hold the names of inputs, never their values.
- **The task host** is published into `taskhost/` beside the program (the server project's targets do it on build and publish) because it has its own dependencies and runtime configuration. A test (`The_task_host_is_found_beside_the_server_in_its_build_output`) proves the build did it; the server does not start without it.
- **The state** is one database for the modules in `RunnerState.Modules`. It is on SQL Server or PostgreSQL, named by the `state:` section of `server.yaml` or by `DBDATAKIT_STATE_RUNNER_ENGINE` and `DBDATAKIT_STATE_RUNNER_CONNECTION`; a runner with SQLite or nothing named does not start (`ServiceStateEngine`). Runners on one database and one group name are a group. The runs a dead process left are marked interrupted at start only when no other instance of the group is live.
- **`--help` is a snapshot.** `tests/DbDataRunner.Tests/help.snapshot.txt` is the help of every noun; a change to a verb's text changes it (`DBDATAKIT_TEST_UPDATE_SNAPSHOTS=1 DBDATAKIT_TEST_SNAPSHOT_FILE=<path to the file>` rewrites it). `scripts/check_docs_commands.py` reads the nouns and verbs from the sources and holds `README.md` to them: a new noun is in the README.
- **A clean break is allowed, never a silent one**: a changed file format fails with a message naming the file.

## Build and test

From this folder: `dotnet build`, then `dotnet test --project tests/DbDataRunner.Tests` (xunit v3, MTP; if the test host cannot start, run the built executable: `tests/DbDataRunner.Tests/bin/Debug/net10.0/DbDataRunner.Tests`; `-class` and `-method` select tests).

- The tests start real servers and real task processes, each with its state in a database of its own on the run's engine (`DBDATAKIT_TEST_STATE_ENGINE`: `postgres` by default, or `sqlserver`; `Shared/src/DbDataKit.Testing.State`). Start the engines with `testenv/testenv.sh up mssql postgres`, then `eval "$(testenv/testenv.sh env dbdatakit)"`; `DBDATAKIT_TEST_REQUIRE_POSTGRES=true` / `DBDATAKIT_TEST_REQUIRE_SQLSERVER=true` make a missing engine a failure, not a skip.
- The sample package is `Shared/tests/DbDataKit.Runner.TestPackage`, published once per run by `dotnet publish --no-build`; `DBDATAKIT_TEST_PUBLISHED_PACKAGE` names a directory published beforehand, and `DBDATAKIT_TEST_ARTIFACTS_PATH` the artifacts path of a build made with `--artifacts-path` (a machine whose disk is small builds elsewhere).
- The tests run the server from the build output of the server's own project (`server-output.txt` in the test output says where), so they use the task host the build put beside it.
- The runner runs in a Linux container under the host service (`docs/host-service.md`), so its suite runs on Linux only. The shared libraries' runner suites (`DbDataKit.Runner.*`) still run on Windows in the Shared suite's Windows jobs.
