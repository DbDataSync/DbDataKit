using Microsoft.Extensions.Logging;

namespace DbDataHost;

/// <summary>What the Windows service does with the command it runs.</summary>
internal static class ServiceCommand
{
    /// <summary>
    /// The command's exit code. A command that throws is logged and ends with 1: left unhandled, it would end the service with exit code 0, which the
    /// service manager takes as an ordinary stop and does not restart.
    /// </summary>
    [DbDataKit.Failures.FailureEdge("a command of the host service")]
    internal static async Task<int> Run(Func<Task<int>> command, ILogger log)
    {
        try
        {
            return await command();
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        catch (Exception e)
        {
            DbDataKit.Failures.FailureLog.Fail(log, e, "the host service");
            return 1;
        }
    }
}
