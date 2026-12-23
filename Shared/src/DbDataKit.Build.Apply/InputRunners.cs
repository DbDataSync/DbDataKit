using DbDataKit.Build.Execution;
using DbDataKit.Build.Models;
using DbDataKit.Build.Planning;

namespace DbDataKit.Build.Apply;

/// <summary>
/// Runs the SELECT of a `target` or `source` resolver on a read session (the only way a statement reaches a target: the read login, a single SELECT, a timeout, two rows at most so that "exactly one" can be told).
/// A failure is reported by its type and the driver's error number, never by the driver's message, which can quote data.
/// </summary>
public sealed class SessionInputRunner(ReadSession session) : IInputQueryRunner
{
    /// <summary>The error number of a database exception (SQL Server's `Number`, PostgreSQL's `SqlState`): what went wrong without the driver's message, which can quote a value.</summary>
    internal static string DriverNumber(Exception ex) => Execution.Failures.Number(ex);

    public async Task<InputQueryResult> RunAsync(RefreshInputResolver resolver, string text, string? origin, CancellationToken ct)
    {
        try
        {
            var (names, rows) = await session.QueryFirstRowsAsync(text, 2, TargetSnapshotReader.ScanTimeoutSeconds, ct);
            return new(names, rows, null);
        }
        catch (GateRefusedException) { throw; }
        catch (Exception ex) when (ex is not OperationCanceledException) { return new([], [], $"failed to run ({Execution.Failures.Describe(ex)})"); }
    }
}

/// <summary>Runs `source` resolvers at the origin of a copy: one read session per origin, opened when the first resolver needs it and closed with the run.</summary>
public sealed class OriginInputRunner(Func<string, CancellationToken, Task<ReadSession>> open, string origin) : IInputQueryRunner, IAsyncDisposable
{
    private ReadSession? session;

    public async Task<InputQueryResult> RunAsync(RefreshInputResolver resolver, string text, string? ignored, CancellationToken ct)
    {
        try { session ??= await open(origin, ct); }
        catch (Exception ex) when (ex is not (OperationCanceledException or GateRefusedException)) { return new([], [], $"could not reach the origin `{origin}` ({Execution.Failures.Describe(ex)})"); }
        return await new SessionInputRunner(session).RunAsync(resolver, text, origin, ct);
    }

    public async ValueTask DisposeAsync() { if (session != null) await session.DisposeAsync(); }
}

/// <summary>Sends a `source` resolver to the origin's session and every other resolver to the load's own.</summary>
public sealed class SourceOrTargetRunner(IInputQueryRunner target, IInputQueryRunner origin) : IInputQueryRunner
{
    public Task<InputQueryResult> RunAsync(RefreshInputResolver resolver, string text, string? where, CancellationToken ct) =>
        resolver.Kind == InputResolverKinds.Source ? origin.RunAsync(resolver, text, where, ct) : target.RunAsync(resolver, text, where, ct);
}
