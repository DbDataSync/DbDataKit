using DbDataKit.Runner.Packaging;
using DbDataKit.Sync.Scripting;

// dbdatakit-testhost <run folder>: runs what the folder's request asks and writes the result beside it. A folder with script-test.json is a
// Sync script's test (ScriptTestRun); otherwise request.json names an integration's compiled tests (IntegrationTestRun).
// Exit codes: 0 when it ran, 64 with the reason on standard error for a request it cannot read.
// Design: docs/integrations.md#running-the-tests-in-the-sandbox
var folder = args.Length == 1 ? args[0] : Directory.GetCurrentDirectory();
return File.Exists(Path.Combine(folder, ScriptTestRun.RequestFile))
    ? await ScriptTestRun.HostAsync(folder, Console.Error)
    : await IntegrationTestRun.HostAsync(folder, Console.Error);
