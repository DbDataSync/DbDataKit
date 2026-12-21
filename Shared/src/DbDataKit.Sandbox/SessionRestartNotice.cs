namespace DbDataKit.Sandbox;

/// <summary>
/// The sentence an administrator reads when a wslc session cannot start because an earlier session still holds its name or its storage and nothing
/// the host tries frees it. It is defined here once: the host's log line uses it, and so will whatever shows the state on the console and in the
/// event log.
/// Design: docs/host-service.md#if-a-session-will-not-start
/// </summary>
public static class SessionRestartNotice
{
    /// <summary>
    /// What happened (the session did not start, with the error's HRESULT and message), why (the earlier session's virtual machine and storage are
    /// still held and WSLService cannot stop), what to do (restart Windows, then start the service), and what the host did.
    /// </summary>
    public static string Text(string session, Exception error, TimeSpan retryEvery) =>
        $"The wslc session '{session}' did not start: 0x{error.HResult:X8} {error.Message.Trim()} " +
        "The session that ran before it is still held: its virtual machine and its storage stay in use, and WSLService cannot stop. " +
        "Windows must be restarted; then start the service. " +
        $"The host stopped retrying in a tight loop and tries again every {retryEvery.TotalMinutes:0} minutes. It does not restart Windows itself.";
}
