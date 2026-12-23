using DbDataKit.Runner.Packaging;

// dbdatakit-testhost <run folder>: runs the compiled tests the folder's request.json names and writes result.json beside it.
// Exit codes: IntegrationTestRun.Ran, or IntegrationTestRun.BadRequest with the reason on standard error.
// Design: docs/integrations.md#running-the-tests-in-the-sandbox
var folder = args.Length == 1 ? args[0] : Directory.GetCurrentDirectory();
return await IntegrationTestRun.HostAsync(folder, Console.Error);
