# INTEGRATIONS-1: native libraries for one platform

## Built so far

- Resolver: one runtimes/<rid>/native/ folder per package, clashes recorded (NativeClash); Platform.RidChainOf(rid) shared with Sync's DriverLibrariesPart.
- Builder: PackageBuildOptions.Platform (default RuntimePlatforms.Current); natives flat in files/bin; platform: appended to package.yaml; refusals.
- Validator: platform: on any package but a definition package (launch.runtime); must be a Runner platform.
- Staging: a package built for another platform fails, naming both.
- Workspace: `runner_platform` in server.yaml (WorkspaceSettings.RunnerPlatform, was SyncPlatform) used by the sync and integration kinds; Sync's default no longer assumes x64.
- Tests: NativeLibraryTests (packaging), RuntimeTests (staging), RuntimeManifestTests, SandboxedTaskTests (a package's native loads in the task host, sandboxed and allowed), WorkspaceIntegrationKindTests.
- Docs: integrations.md "Native libraries", Runner.Abstractions README, release note.

## Not built yet

- The test host (SANDBOX-6, backup/sandbox-6, not merged): IntegrationTester.RuntimeClosure must put native files into Closure.Native.

## Choices

- Sqlite is carried by the task host itself (DbDataKit.State), so the run test uses a package with a native the host does not carry (SQLite's engine renamed libprobe_native) and a DllImport.
- RunnerPlatform is one setting for the Sync and integration kinds (one fact).
- linux-arm64 is not added to RuntimePlatforms.Supported (an open question of the open design); natives for it are refused naming the platforms.
