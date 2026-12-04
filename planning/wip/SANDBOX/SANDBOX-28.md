# SANDBOX-28: sandboxed tasks on a Runner on Windows over wslc (work in progress)

## Choice of channel

A relay inside the session, over the relay process's standard input and output (written in docs/sandbox.md, "The run's one channel on Windows",
with the reason). The port mapping needs the container on a bridged network, with an interface and a route to the host's loopback.

## Built so far

- `Shared/src/DbDataKit.Sandbox.Relay`: the frames (`RelayChannel`) and the relay inside the container (`ContainerRelay`); tests in
  `DbDataKit.Sandbox.Tests/RelayChannelTests.cs` (pass on Linux).
- `DbDataSandbox/src/DbDataSandbox.Relay`: the program `dbdatakit-sandbox-relay.dll`, published into `relay\` beside the Windows launcher.
- The request field `relay` (refused on Linux), the settings `relay.program` and `relay.start_seconds`, `shared` readable by served accounts on
  Windows, the refusal naming DbDataSandbox on Windows.
- `WslcContainers`: a relayed run starts the relay as the container's first process, then the command beside it.
- The Runner on Windows asks for the relay and connects `runner.sock` (Windows AF_UNIX) to its named pipe.
- CI: the wslc job builds the Runner's execution tests and runs `SandboxedTaskTests`' container test against the service DbDataSandbox.

## Not built yet

- the CI run on Windows Server 2025 (dispatched on this branch); fixes it shows.

## Open questions and defaults

- Default: the relay needs `dotnet` in the runtime's image (the relay is a .NET program shared from the launcher's folder). Example: an
  administrator lists a Python image as a runtime; a relayed run in it fails before its command starts, naming the image and saying it needs
  dotnet. The Runner's sandboxed tasks always use the runtime `dotnet`, so they are not affected.
- Default: `relay.start_seconds` 30 and at most 64 connections per run.
- Default: the served accounts may read the launcher's `shared` folder on Windows (as every account may on Linux): the Runner checks a share it
  made against its files, which failed before on Windows.
- Note: docs/architecture.md ("Planned architecture changes", the sandbox entry) says "On a Linux Runner, a task written for hosted connections
  runs in the sandbox"; Windows now does too. The file changes only with the owner's approval.
