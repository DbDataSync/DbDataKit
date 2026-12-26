using DbDataKit.Connections.Api;
using DbDataKit.Jobs;

namespace DbDataKit.Runner.Protocol.Server;

/// <summary>
/// A task asks to open a slot of its run as a hosted connection: the run, the slot, the connection the channel binds it to, the connection API and the login role (<c>default</c>, <c>read</c> or <c>write</c>). <paramref name="DryRun"/>: the run
/// is a dry run, so nothing that changes the system is carried out. <paramref name="RecordHttp"/>: the run was started with recording on, so an HTTP connection keeps its exchanges for the run's page.
/// </summary>
public sealed record HostedOpenRequest(Guid RunId, TaskRef Task, string Slot, string Connection, ConnectionApiId Api, string Role, bool DryRun = false, bool RecordHttp = false);

/// <summary>
/// A connection the connector runtime opened for a slot: one of <c>IFilesConnection</c>, <c>IDatabaseConnection</c> or <c>IHttpConnection</c>, already wrapped by the runtime so that every call on it is checked against the binding and the
/// outbound list, traced and audited. The protocol host only passes calls to it and never sees a login.
/// </summary>
/// <param name="Connection">The connection API's object.</param>
/// <param name="Name">The connection the channel binds the slot to.</param>
/// <param name="Engine">A database's engine, a files connection's kind, or <c>http</c>.</param>
/// <param name="ReadOnly">The binding allows reads only.</param>
public sealed record HostedConnection(IAsyncDisposable Connection, ConnectionApiId Api, string Name, string Engine, bool ReadOnly);

/// <summary>How many handles one run may hold open at once. A call that would open one more is refused, naming the limit.</summary>
public sealed record HostedHandleLimits
{
    /// <summary>Connection handles open at once in one run.</summary>
    public int Connections { get; init; } = 16;

    /// <summary>Data handles (files and query results) open at once in one run.</summary>
    public int Data { get; init; } = 64;
}

/// <summary>
/// The connector runtime as the protocol host sees it: it opens the connection a slot is bound to, with the login it holds, for a task that asks with <c>OpenConnection</c>. The runner's implementation checks the binding and the
/// outbound list, traces and audits every call; a test's answers from connection fakes. A refusal or failure is a <see cref="ConnectionApiException"/>, which reaches the task classified.
/// </summary>
public interface IConnectorRuntime
{
    HostedHandleLimits Limits { get; }

    Task<HostedConnection> OpenAsync(HostedOpenRequest request, CancellationToken ct);

    /// <summary>A handle of the run could not be closed cleanly, when the task closed it or the run ended: the runtime logs it. The run goes on.</summary>
    void CloseFailed(Guid runId, string handle, Exception error);
}
