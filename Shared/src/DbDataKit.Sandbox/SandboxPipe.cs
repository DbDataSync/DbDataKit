using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Sandbox;

/// <summary>
/// The launcher's named pipe on Windows, where it answers the same messages as on its Unix socket on Linux (<see cref="SandboxProtocol"/>). Two
/// gates keep other accounts out, as the socket's group and its peer credentials do on Linux:
/// <list type="bullet">
/// <item>the pipe's access list lets only the served accounts (<see cref="SandboxLauncherSettings.ServedSids"/>) and the launcher's own account
/// open it, and refuses every connection from another machine;</item>
/// <item>each caller's account is read from its token once its first message is in, and a caller whose SID is not served is refused.</item>
/// </list>
/// </summary>
[SupportedOSPlatform("windows")]
public static class SandboxPipe
{
    /// <summary>The launcher's pipe unless its settings name another.</summary>
    public const string DefaultName = "dbdatakit-sandbox";

    /// <summary>Answers callers on the pipe <paramref name="name"/> until <paramref name="cancel"/> fires; each connection is one run or share.</summary>
    [DbDataKit.Failures.FailureEdge("the sandbox pipe's serving loop")]
    public static async Task ServeAsync(SandboxLauncher launcher, string name, ILogger log, CancellationToken cancel)
    {
        var security = Security(launcher.Settings.ServedSids);
        var sessions = new List<Task>();
        // the first instance fails when another program already holds a pipe of this name, so no other program can stand in for the launcher
        var options = PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance;
        while (!cancel.IsCancellationRequested)
        {
            var pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, options, 0, 0, security);
            options &= ~PipeOptions.FirstPipeInstance;
            try
            {
                await pipe.WaitForConnectionAsync(cancel);
            }
            catch (OperationCanceledException)
            {
                await pipe.DisposeAsync();
                break;
            }
            sessions.RemoveAll(s => s.IsCompleted);
            sessions.Add(Task.Run(async () =>
            {
                try
                {
                    await using (pipe) await SandboxProtocol.ServeAsync(launcher, pipe, () => Caller(pipe), log, cancel);
                }
                catch (Exception e)
                {
                    // a caller's session that fails ends that caller only; its error is logged, not left on a task nobody reads
                    DbDataKit.Failures.FailureLog.Fail(log, e, "a caller's session with the sandbox launcher");
                }
            }, CancellationToken.None));
        }
        // the open runs close with the launcher: their containers are removed and their folders deleted
        await Task.WhenAll(sessions);
    }

    /// <summary>
    /// The pipe's access list: read and write for each served account, full control for the launcher's own account, and every connection from
    /// another machine refused (the NETWORK group).
    /// </summary>
    public static PipeSecurity Security(IEnumerable<string> servedSids)
    {
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        var self = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("The launcher's account has no SID.");
        security.AddAccessRule(new PipeAccessRule(self, PipeAccessRights.FullControl, AccessControlType.Allow));
        foreach (var sid in servedSids)
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(sid), PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, AccessControlType.Allow));
        return security;
    }

    // The client connects at identification level (SandboxClient): the launcher can read who it is and cannot act as it.
    private static SandboxCaller Caller(NamedPipeServerStream pipe)
    {
        string? sid = null;
        pipe.RunAsClient(() =>
        {
            using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
            sid = identity.User?.Value;
        });
        return new SandboxCaller(-1, -1, sid ?? "an account with no SID");
    }
}
