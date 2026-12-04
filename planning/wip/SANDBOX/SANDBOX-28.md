# SANDBOX-28: fixes for batch 11's Windows jobs (work in progress)

## Built so far

Nothing yet. Two Windows jobs of batch 11 fail on this task's build changes:

- `runner / windows`: `dotnet publish src/DbDataRunner.Server -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true` fails with
  NETSDK1151, because DbDataSandbox references the relay program.
- `kit / test (windows-latest)`: CS2012 on DbDataKit.Sandbox.Wslc.dll. The relay projects are built twice: once by the solution, and once more
  through the launcher publish that a service build starts (`DbDataSandbox/sandbox-beside.targets`), whose PublishDir and SelfContained reach
  the references as global properties.

## Not built yet

- Keep the relay references at the solution's global properties, publish the relay only into a publish output, and stop the executable check.
- Show with a build log that each relay project builds once per target framework.

## Open questions and defaults

None yet.
