using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.WSL.Containers;

namespace DbDataKit.Sandbox.Wslc;

/// <summary>
/// Starts the wslc session after a crash may have left one behind: the start runs on a thread of its own with a time limit, the one remedy the
/// lab found harmless (<c>wslc --session &lt;name&gt; system session terminate</c>, as a process with a time limit) runs when the name or its disk
/// is still taken, and when that frees nothing the host backs off and says that Windows must be restarted (<see cref="SessionStart"/>).
/// The other things that could free a session (ending its VM worker, stopping <c>WSLService</c> or <c>vmcompute</c> by force) did not in the lab on
/// either WSL version, and each stops every other WSL workload of the machine, so the host does not try them.
/// Design: docs/host-service.md#after-a-crash
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public static class WslcSessionStart
{
    /// <summary><c>ERROR_ALREADY_EXISTS</c>: a session of that name exists.</summary>
    public const int AlreadyExists = unchecked((int)0x800700B7);

    /// <summary><c>ERROR_SHARING_VIOLATION</c>: the session's disk is attached to a virtual machine that is still there.</summary>
    public const int SharingViolation = unchecked((int)0x80070020);

    /// <summary>Whether an error of the session's start says an earlier session still holds its name or its disk.</summary>
    public static bool NameTaken(Exception e) => e is COMException { HResult: AlreadyExists or SharingViolation };

    /// <summary>The remedies the host tries, in order: wslc's own end of the session, as a process with a time limit.</summary>
    public static IReadOnlyList<SessionRemedy> Remedies(ILogger log) =>
    [
        new SessionRemedy("wslc system session terminate", async (name, cancel) =>
        {
            if (!File.Exists(WslcCommand.WslcPath)) return false;
            var result = await WslcCommand.RunAsync(WslcCommand.WslcPath, ["--session", name, "system", "session", "terminate"], TimeSpan.FromSeconds(60), cancel);
            log.LogInformation("wslc --session {Name} system session terminate: {Result}", name, result);
            return !result.TimedOut;
        }),
    ];

    /// <summary>
    /// Makes a session with <paramref name="makeSession"/> and starts it, retrying as <see cref="SessionStart"/> says. Each attempt makes a new
    /// session object, since a session that failed to start is not started again.
    /// </summary>
    public static Task<Session> StartAsync(Func<Session> makeSession, string name, ILogger log, Action<string?>? restartNeeded, CancellationToken cancel,
        SessionStartOptions? options = null) =>
        SessionStart.StartAsync(name, () =>
        {
            var session = makeSession();
            try
            {
                session.Start();
                return session;
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }, NameTaken, Remedies(log), options ?? new SessionStartOptions(), log, restartNeeded, cancel);
}
