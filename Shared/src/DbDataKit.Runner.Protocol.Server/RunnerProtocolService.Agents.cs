using System.Text.Json;
using DbDataKit.Connections.Api;
using DbDataKit.Runner.Protocol.V1;
using DbDataKit.State;
using Google.Protobuf;
using Grpc.Core;

namespace DbDataKit.Runner.Protocol.Server;

/// <summary>
/// The agent calls: a run reads the definitions it was given (<see cref="TaskStart.Definitions"/>), opens the model of one of its agents (<see cref="TaskStart.AgentModels"/>) as a hosted connection, and asks it one turn at a time. The
/// runner keeps each handle's turns as one conversation of the agent (origin <c>runner</c>) with the tokens, the price and what the turn was given, and keeps the result of an evaluation run of its built-in package as the runner installed it.
/// Design: docs/agent-tools.md#unattended-agents-on-a-runner
/// </summary>
internal sealed partial class RunnerProtocolService
{
    /// <summary>The most bytes one definition's files may hold together, so a definition crosses in one message.</summary>
    internal const long MaxDefinitionBytes = 3 * 1024 * 1024;

    public override Task<ReadDefinitionReply> ReadDefinition(ReadDefinitionRequest request, ServerCallContext context) => Guard(async () =>
    {
        var session = Started(context);
        var start = session.Grant.Start;
        var key = $"{request.Kind}:{request.Name}";
        if (!start.Definitions.TryGetValue(key, out var version))
            throw Refuse(StatusCode.PermissionDenied, $"The {request.Kind} '{request.Name}' is not one this run was given: the package of {start.Task} does not depend on it, or it is not active in channel '{start.Task.Channel}'.");
        var database = session.Grant.Environment.Database;
        var stored = new DefinitionStore(database).Get(request.Kind, request.Name, version)
            ?? throw Refuse(StatusCode.NotFound, $"The version {version} of the {request.Kind} '{request.Name}' is no longer on this runner.");
        var payloads = new PayloadStore(database);
        var artifacts = new DefinitionPublisher(database, new DefinitionKinds(), payloads, "runner").Artifacts(request.Kind, request.Name, version);
        var size = artifacts.Sum(a => a.Size);
        if (size > MaxDefinitionBytes)
            throw Refuse(StatusCode.ResourceExhausted, $"The files of the {request.Kind} '{request.Name}' (version {version}) hold {size} bytes, more than the {MaxDefinitionBytes} a run reads in one call.");
        var reply = new ReadDefinitionReply { Kind = request.Kind, Name = request.Name, Version = version, Manifest = stored.Content };
        reply.DependsOn.AddRange(stored.DependsOn);
        foreach (var artifact in artifacts)
        {
            await using var reader = PublishArtifacts.Open(payloads, artifact);
            using var copy = new MemoryStream();
            await reader.CopyToAsync(copy, context.CancellationToken).ConfigureAwait(false);
            reply.Files.Add(new DefinitionFileMessage { Path = artifact.Path, Content = ByteString.CopyFrom(copy.GetBuffer(), 0, (int)copy.Length) });
        }
        return reply;
    });

    /// <summary>
    /// The model of an agent the run was given, opened by the connector runtime with the key the runner holds. The handle is one conversation of the agent, started here, and each <c>ModelChat</c> on it is a turn the runner records.
    /// </summary>
    private static async Task<OpenConnectionReply> OpenModelAsync(RunSession session, HostedHandles handles, string agent, CancellationToken ct)
    {
        var start = session.Grant.Start;
        if (!start.AgentModels.TryGetValue(agent, out var binding) || !start.Definitions.TryGetValue($"agent:{agent}", out var version))
            throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, "agent-not-given"),
                $"The agent '{agent}' is not one this run was given: the package of {start.Task} does not depend on it (depends_on `agent:{agent}`), or it is not active in channel '{start.Task.Channel}'.");
        var hosted = await handles.Runtime.OpenAsync(new HostedOpenRequest(start.RunId, start.Task, agent, binding, HostedModels.Id, "default"), ct).ConfigureAwait(false);
        string handle;
        try { handle = handles.Add(hosted); }
        catch
        {
            await hosted.Connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        var conversation = Guid.NewGuid().ToString("D");
        new AgentStore(session.Grant.Environment.Database).Start(conversation, agent, version.ToString(System.Globalization.CultureInfo.InvariantCulture), Person(start), $"{start.Task}", AgentStore.RunnerOrigin, start.Task.Channel,
            title: $"run {start.RunId:D}");
        session.Conversations[handle] = new RunConversation(conversation, agent, version);
        return new OpenConnectionReply { Handle = handle, Api = hosted.Api.ToString(), Connection = hosted.Name, Engine = hosted.Engine, ReadOnly = hosted.ReadOnly };
    }

    /// <summary>Who a run's conversation is recorded as: the task, since no person is in it.</summary>
    private static string Person(TaskStart start) => $"task:{start.Task.Package}/{start.Task.Task}";

    public override Task<ModelChatReply> ModelChat(ModelChatRequest request, ServerCallContext context) => Guard(context, async () =>
    {
        var session = Started(context);
        var model = Hosted(session).Connection<IHostedModel>(request.Handle, HostedModels.Id);
        if (request.RequestJson.Length > HostedModels.MaxRequestChars)
            throw Invalid("request-too-large", $"A model request is at most {HostedModels.MaxRequestChars} characters of JSON; this one is {request.RequestJson.Length}.");
        if (!session.Conversations.TryGetValue(request.Handle, out var conversation))
            throw Invalid("not-a-model", $"The handle '{request.Handle}' is not a model this run opened.");
        var answer = await model.ChatAsync(request.RequestJson, context.CancellationToken).ConfigureAwait(false);
        var turn = conversation.Next();
        var start = session.Grant.Start;
        new AgentStore(session.Grant.Environment.Database).RecordTurn(conversation.Id, turn, Person(start), conversation.Agent, conversation.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), answer.Model,
            answer.InputTokens, answer.OutputTokens, answer.Cost, null, request.HasContextRecord ? request.ContextRecord : null);
        return new ModelChatReply { ResponseJson = answer.ResponseJson, Model = answer.Model, Turn = turn, Cost = answer.Cost.ToString(System.Globalization.CultureInfo.InvariantCulture) };
    });

    public override Task<RecordEvaluationReply> RecordEvaluation(RecordEvaluationRequest request, ServerCallContext context) => Guard(() =>
    {
        var session = Started(context);
        var start = session.Grant.Start;
        if (!IsBuiltInAgentsRun(start, session.Grant.Environment.Database))
            throw Refuse(StatusCode.PermissionDenied, $"Only a run of the runner's built-in package {AgentsPackage.Name}, as the runner installed it from its own program, keeps an evaluation; {start.Task} version {start.PackageVersion} is not one.");
        EvaluationRunRow? sent;
        try { sent = JsonSerializer.Deserialize<EvaluationRunRow>(request.ResultJson, RunContextJson); }
        catch (JsonException e) { throw new RpcException(new Status(StatusCode.InvalidArgument, $"The evaluation's result does not read: {e.Message}", e)); }
        if (sent is null) throw Refuse(StatusCode.InvalidArgument, "The evaluation's result is empty.");
        if (!start.Definitions.TryGetValue($"agent:{sent.Agent}", out var version))
            throw Refuse(StatusCode.PermissionDenied, $"The agent '{sent.Agent}' is not one this run was given, so its evaluation is not kept.");
        // what the run was given, never what it says: the version, the channel and the run's id
        var id = start.RunId.ToString("D");
        var row = sent with
        {
            Id = id, AgentVersion = version.ToString(System.Globalization.CultureInfo.InvariantCulture), Channel = start.Task.Channel, Trigger = "runner",
            Cases = [.. sent.Cases.Select(c => c with { RunId = id })],
        };
        new EvaluationStore(session.Grant.Environment.Database).Save(row);
        return Task.FromResult(new RecordEvaluationReply { Id = id });
    });

    private static readonly JsonSerializerOptions RunContextJson = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Whether the run is of the built-in package <see cref="AgentsPackage.Name"/> in a version the runner installed itself (<see cref="BuiltInPackageNames.Installer"/> published it), never one a publisher sent under that name: a score is
    /// what a promotion trusts, so it comes only from the runner's own code.
    /// </summary>
    private static bool IsBuiltInAgentsRun(TaskStart start, StateDatabase database) =>
        start.Task.Package == AgentsPackage.Name
        && int.TryParse(start.PackageVersion, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var version)
        && new DefinitionStore(database).Get(DefinitionKindNames.Integration, AgentsPackage.Name, version)?.PublishedBy == BuiltInPackageNames.Installer;
}

/// <summary>The conversation one model handle of a run records its turns in, and the count of its turns.</summary>
internal sealed class RunConversation(string id, string agent, int version)
{
    private int _turns;

    public string Id { get; } = id;

    public string Agent { get; } = agent;

    public int Version { get; } = version;

    public int Next() => Interlocked.Increment(ref _turns);
}
