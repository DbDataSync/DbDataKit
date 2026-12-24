using DbDataKit.Jobs;
using DbDataKit.Runner.EngineHost;
using DbDataKit.Runner.Protocol;
using DbDataKit.Runner.TaskHost;

// dbdatakit-taskhost: started by a runner for one run of one task of a .NET package (plan 28a R06, DR1).
// It reads where to connect, the run token, the package assembly and the task's name from its environment (never argv), loads the package into its own load context,
// finds the job class with [RunnerTask("<task>")], and runs it through DbDataKit.Jobs against the runner's socket. The job's outcome goes to the runner as the end message; the exit code only says
// whether the host itself got that far (TaskHostExitCodes: 0 = the end message was sent, whatever the outcome was; anything else = the host failed before or while doing so).
const string Program = "dbdatakit-taskhost";
var assemblyPath = Environment.GetEnvironmentVariable(RunnerProtocolNames.AssemblyVariable);
if (string.IsNullOrWhiteSpace(assemblyPath))
{
    Console.Error.WriteLine($"{Program}: the task host needs {RunnerProtocolNames.AssemblyVariable} (the package assembly) in its environment.");
    return TaskHostExitCodes.BadEnvironment;
}

if (!File.Exists(assemblyPath))
{
    Console.Error.WriteLine($"{Program}: the package assembly '{assemblyPath}' does not exist.");
    return TaskHostExitCodes.BadEnvironment;
}

return await TaskHostRun.RunAsync(Program, task => new TaskHostJob(PackageJobs.Find(new PackageLoadContext(assemblyPath), task), new RemoteRunOptions { SlotFactory = DbDataKit.Jobs.Http.OutsideHttp.SlotFactory }));

namespace DbDataKit.Runner.TaskHost
{
    internal static class PackageJobs
    {
        /// <summary>The one job class of the package assembly that declares the task.</summary>
        internal static Type Find(PackageLoadContext context, string taskName)
        {
            var assembly = context.LoadPackage();
            var name = assembly.GetName().Name ?? context.AssemblyPath;
            return TaskJobs.Find(TaskJobs.Of(assembly), taskName, name)
                   ?? throw new InvalidOperationException($"{name} has no job class with [RunnerTask(\"{taskName}\")].");
        }
    }
}
