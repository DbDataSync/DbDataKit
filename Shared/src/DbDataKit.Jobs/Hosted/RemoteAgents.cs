using DbDataKit.Jobs.Api;
using DbDataKit.Runner.Protocol.V1;
using Grpc.Core;

namespace DbDataKit.Jobs;

/// <summary>The connection API of an agent's model, as a run opens it with <c>OpenConnection</c>: <c>model/1</c>, with the agent's name as the slot.</summary>
public static class ModelApi
{
    public const string Name = "model";

    public const int Version = 1;

    /// <summary>The API as the protocol names it: <c>model/1</c>.</summary>
    public const string Id = "model/1";
}

/// <summary>The agents of a run that was given none: every call is refused, naming what to do.</summary>
internal sealed class NoAgents : IRunAgents
{
    public static readonly NoAgents Instance = new();

    private const string Why = "This run was given no agent: its package depends on none (depends_on `agent:<name>`), or the run is in process with no agents given (RunnerEnvironment.Agents).";

    public IReadOnlyDictionary<string, int> Given { get; } = new Dictionary<string, int>();

    public Task<RunDefinition> ReadAsync(string kind, string name, CancellationToken ct = default) => throw new RunDefinitionException($"The run was not given the {kind} '{name}'. {Why}");

    public Task<IModelConnection> OpenModelAsync(string agent, CancellationToken ct = default) => throw new RunDefinitionException($"The run was not given the agent '{agent}'. {Why}");

    public Task<string> RecordEvaluationAsync(string resultJson, CancellationToken ct = default) => throw new InvalidOperationException("This run keeps no evaluation: only a run of the Runner's built-in package dbdatakit-agents does.");
}

/// <summary>
/// The agents of a run behind the protocol: the definitions the start message named (<see cref="StartInfo.Definitions"/>), read with <c>ReadDefinition</c>; an agent's model opened with <c>OpenConnection</c> (<see cref="ModelApi.Id"/>) and asked with
/// <c>ModelChat</c>; an evaluation's result sent with <c>RecordEvaluation</c>. The runner decides what the run may read and open; a refusal arrives as the runner worded it.
/// </summary>
internal sealed class RemoteAgents(RunnerApi.RunnerApiClient client, Metadata headers, IReadOnlyDictionary<string, int> given) : IRunAgents
{
    public IReadOnlyDictionary<string, int> Given { get; } = given;

    private static Exception Refused(RpcException e) => e.StatusCode switch
    {
        StatusCode.PermissionDenied or StatusCode.NotFound or StatusCode.FailedPrecondition => new RunDefinitionException(e.Status.Detail, e),
        _ => Hosted.HostedChannel.Translate(e),
    };

    public async Task<RunDefinition> ReadAsync(string kind, string name, CancellationToken ct = default)
    {
        try
        {
            var reply = await client.ReadDefinitionAsync(new ReadDefinitionRequest { Kind = kind, Name = name }, headers, cancellationToken: ct).ResponseAsync.ConfigureAwait(false);
            return new RunDefinition(reply.Kind, reply.Name, reply.Version, reply.Manifest, [.. reply.Files.Select(f => new RunDefinitionFile(f.Path, f.Content.ToByteArray()))], [.. reply.DependsOn]);
        }
        catch (RpcException e) { throw Refused(e); }
    }

    public async Task<IModelConnection> OpenModelAsync(string agent, CancellationToken ct = default)
    {
        var channel = new Hosted.HostedChannel(client, headers);
        var reply = await channel.Unary(() => client.OpenConnectionAsync(new OpenConnectionRequest { Slot = agent, Api = ModelApi.Id, Role = "default" }, headers, cancellationToken: ct)).ConfigureAwait(false);
        return new RemoteModelConnection(channel, reply.Handle, agent);
    }

    public async Task<string> RecordEvaluationAsync(string resultJson, CancellationToken ct = default)
    {
        try
        {
            return (await client.RecordEvaluationAsync(new RecordEvaluationRequest { ResultJson = resultJson }, headers, cancellationToken: ct).ResponseAsync.ConfigureAwait(false)).Id;
        }
        catch (RpcException e) { throw Refused(e); }
    }
}

/// <summary>An agent's model held by the runner: each request is one <c>ModelChat</c> on the handle, and closing it closes the handle.</summary>
internal sealed class RemoteModelConnection(Hosted.HostedChannel channel, string handle, string agent) : IModelConnection
{
    private bool _closed;

    public string Agent { get; } = agent;

    public async Task<ModelAnswer> ChatAsync(string requestJson, string? contextRecord, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        var request = new ModelChatRequest { Handle = handle, RequestJson = requestJson };
        if (contextRecord is not null) request.ContextRecord = contextRecord;
        var reply = await channel.Unary(() => channel.Client.ModelChatAsync(request, channel.Headers, cancellationToken: ct)).ConfigureAwait(false);
        return new ModelAnswer(reply.ResponseJson, reply.Model, reply.Turn, decimal.TryParse(reply.Cost, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var cost) ? cost : 0m);
    }

    public async ValueTask DisposeAsync()
    {
        if (_closed) return;
        _closed = true;
        await channel.CloseAsync(handle).ConfigureAwait(false);
    }
}
