using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using DbDataKit.Operations;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Server;

/// <summary>
/// The operations of the servers this console manages, as the console offers them to agents beside its own: each server lists its operations through the relay
/// (<see cref="ConsoleRelay.OperationsOfAsync"/>), and each one becomes a <see cref="RelayedOperation"/> named after its server (<c>package_publish_on_runner_east</c>). An agent's call of one runs
/// through the console's <see cref="OperationPipeline"/> (its needs, the agent data rules, the approval in the person's inbox, the audit) and is then sent to the server as the person, where the
/// server checks its needs again with the same code. A server's list is kept for a few minutes, and asked for when the console starts and when the server joins; a server that does not
/// answer offers what it listed last, or nothing, and a description this console cannot read is left out and logged.
/// Design: docs/agent-tools.md#the-consoles-mcp-endpoint
/// </summary>
public sealed class ConsoleServerOperations(ConsoleInstances instances, ConsoleRelay relay, IUserAccounts users, ILogger<ConsoleServerOperations> logger, TimeProvider? clock = null)
{
    private static readonly TimeSpan Age = TimeSpan.FromMinutes(5);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, (IReadOnlyList<JsonObject> Descriptions, DateTimeOffset At)> _listed = new(StringComparer.Ordinal);

    // the server an operation's name ends with, to the instance it was listed by
    private readonly ConcurrentDictionary<string, string> _instances = new(StringComparer.Ordinal);

    /// <summary>Every server's operations, server by server in the order they joined, each server's in the order it listed them.</summary>
    public async Task<IReadOnlyList<Operation>> AllAsync(CancellationToken cancellation)
    {
        var listed = new List<(RegisteredInstance Instance, IReadOnlyList<JsonObject> Descriptions)>();
        foreach (var instance in instances.Registry.All()) listed.Add((instance, (await DescriptionsOfAsync(instance, fresh: false, cancellation)).Descriptions));
        return Build(listed, log: true);
    }

    /// <summary>
    /// Asks one server for its operations now, whatever is kept of it, and keeps the answer, so <see cref="Known"/> has them before any agent's call: the console lists each server when it starts
    /// and when a server joins (<see cref="ConsoleServerOperationsListing"/>). False when the server did not answer; what it listed before is kept.
    /// </summary>
    public async Task<bool> ListAsync(RegisteredInstance instance, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var (descriptions, answered) = await DescriptionsOfAsync(instance, fresh: true, cancellation);
        // the descriptions are read once here, so a server whose list this console cannot read is logged when it is listed, not on every check
        if (answered) Build([(instance, descriptions)], log: true);
        return answered;
    }

    /// <summary>Whether the server has answered a request for its operations since this console started, with its list or with none to offer.</summary>
    public bool HasAnswered(string instanceId) => _listed.ContainsKey(instanceId);

    /// <summary>
    /// The operations each server listed last, without asking any server: what an agent's definition is checked against and its screens describe. A server not asked yet in this process offers
    /// nothing here.
    /// </summary>
    public IReadOnlyList<Operation> Known() =>
        Build([.. instances.Registry.All().Select(i => (i, _listed.TryGetValue(i.InstanceId, out var known) ? known.Descriptions : (IReadOnlyList<JsonObject>)[]))], log: false);

    private List<Operation> Build(IEnumerable<(RegisteredInstance Instance, IReadOnlyList<JsonObject> Descriptions)> listed, bool log)
    {
        var all = new List<Operation>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (instance, descriptions) in listed)
        {
            // two servers whose names read the same as words are told apart by their ids
            var server = RelayedOperation.ServerName(instance.Name);
            if (!names.Add(server)) names.Add(server = RelayedOperation.ServerName(instance.InstanceId));
            _instances[server] = instance.InstanceId;
            foreach (var description in descriptions)
            {
                var instanceId = instance.InstanceId;
                var (operation, problem) = RelayedOperation.From(description, server, (caller, input, ct) => SendAsync(instanceId, (string)description["noun"]!, (string)description["verb"]!, caller, input, ct));
                if (operation is null) { if (log) logger.LogWarning("The console does not offer an operation of {Server}: {Problem}", instance.Name, problem); }
                else if (all.Any(o => o.ToolName == operation.ToolName)) { if (log) logger.LogWarning("{Server} lists '{Operation}' twice; the console offers the first", instance.Name, operation.Name); }
                else all.Add(operation);
            }
        }
        return all;
    }

    /// <summary>The operation <paramref name="noun"/> <paramref name="verb"/> of the server <paramref name="instance"/>, as the console offers it (<c>task run on runner-1</c>); null when the server does not offer it.</summary>
    public async Task<Operation?> OfAsync(RegisteredInstance instance, string noun, string verb, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var all = await AllAsync(cancellation);
        return all.FirstOrDefault(o => o is RelayedOperation { Server: { } server } && o.Noun == noun && o.Verb == verb
            && _instances.TryGetValue(server, out var id) && id == instance.InstanceId);
    }

    /// <summary>
    /// The caller of one operation: for a server's operation, the person with the roles they hold on that server and in each of its projects (the ones the relay's token gives them there), so the
    /// console's check of the operation's needs reads the project from the input as the server does, and the two agree; for the console's own, the caller as it is.
    /// </summary>
    public OperationCaller CallerOn(Operation operation, OperationCaller caller)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(caller);
        if (operation is not RelayedOperation { Server: { } server }) return caller;
        if (!_instances.TryGetValue(server, out var instanceId) || instances.Registry.Find(instanceId) is not { } instance || users.Get(caller.Person) is not { } user)
            return caller with { Roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase), Grants = [] };
        return caller with
        {
            Roles = OperationEndpoints.RoleNames(relay.RolesHeldOn(instance, user.Id)),
            Grants = OperationEndpoints.ProjectGrants(relay.ProjectRolesHeldOn(instance, user.Id)),
        };
    }

    private async Task<(IReadOnlyList<JsonObject> Descriptions, bool Answered)> DescriptionsOfAsync(RegisteredInstance instance, bool fresh, CancellationToken cancellation)
    {
        var now = _clock.GetUtcNow();
        var had = _listed.TryGetValue(instance.InstanceId, out var known);
        if (!fresh && had && now - known.At < Age) return (known.Descriptions, true);
        var (status, body) = await relay.OperationsOfAsync(instance, cancellation);
        if (status == 200 && body?[OperationDescriptions.OperationsProperty] is JsonArray listed)
        {
            IReadOnlyList<JsonObject> descriptions = [.. listed.OfType<JsonObject>()];
            _listed[instance.InstanceId] = (descriptions, now);
            return (descriptions, true);
        }
        if (status == 404)
        {
            // a server that offers no operations (an older one, or one whose operations are still to come)
            _listed[instance.InstanceId] = ([], now);
            return ([], true);
        }
        logger.LogWarning("{Server} did not list its operations (status {Status}); the console offers what it listed before, if anything", instance.Name, status);
        return (had ? known.Descriptions : [], false);
    }

    /// <summary>
    /// Sends one call that the console's pipeline let through to the server, as the person the caller names, as that person is now, with the name of the MCP client an outside agent's call came
    /// through, or the model provider of the built-in agent's. The server's refusal or failure comes back as a failure of the operation, in the server's words, with its code and diagnostics.
    /// </summary>
    private async Task<JsonObject> SendAsync(string instanceId, string noun, string verb, OperationCaller caller, JsonObject input, CancellationToken cancellation)
    {
        if (instances.Registry.Find(instanceId) is not { } instance)
            throw new OperationFailedException($"The server that offered '{noun} {verb}' is no longer known to this console. Nothing ran.") { Reason = OperationFailures.NotFound };
        if (users.Get(caller.Person) is not { Enabled: true } user)
            throw new OperationFailedException($"{caller.Person} cannot sign in to this console any more. Nothing ran.");
        // an outside agent's call names its MCP client to the server, and the built-in agent's the model provider that answered its turn, for the server's record only
        var client = caller.Connection == OperationConnection.McpClient ? caller.Via : null;
        var provider = caller.Connection == OperationConnection.EmbeddedAgent ? caller.Via : null;
        // a run that carries the statements a person approved goes with the console's signature of them, made for the person as they are now; the Runner starts a task that changes table structure only with it
        var approval = DdlApproval.Carries(noun, verb, input) is { } run
            ? await relay.ControlApprovalAsync(instance, user.Id, user.DisplayName, run.Task, run.Version, run.Inputs, run.Statements, cancellation)
            : null;
        var (status, body) = await relay.CallOperationAsync(instance, user.Id, user.DisplayName, noun, verb, input, cancellation, client, provider, approval);
        if (status == 200 && body is JsonObject output) return output;
        // the server's sentence, with the code, the diagnostics and the details its failure carried, so the agent reads each problem on its line as on the server's own screen; a server that did not
        // answer (the relay's 502 says so in its own words) is a failure of its own reason, answered 502 on the web
        throw OperationFailedException.FromAnswer(body, $"{instance.Name} answered {status}.", prefix: status == 502 ? null : $"{instance.Name}: ",
            reason: status switch { 404 => OperationFailures.NotFound, 409 => OperationFailures.Conflict, 502 => OperationFailures.Upstream, _ => null });
    }
}

/// <summary>
/// Lists every server's operations when the console starts, and a server's again as soon as it joins (<see cref="InstanceRegistry.Recorded"/>), so <c>agent check</c> and the Agents
/// page know a server's operations whatever was done before. A server that does not answer is asked again later, waiting longer each time (<see cref="Waits"/>). After those tries, a server that has
/// never answered since the console started is asked every five minutes until it answers or is forgotten, so a definition's check does not pass or fail by when a server came back; one that
/// answered before is asked when an agent's call needs its list. Design: docs/agent-tools.md#the-consoles-mcp-endpoint
/// </summary>
public sealed class ConsoleServerOperationsListing(InstanceRegistry registry, ConsoleServerOperations operations, ILogger<ConsoleServerOperationsListing> log, TimeProvider? clock = null) : BackgroundService
{
    /// <summary>The waits before each further try of a server that did not answer; a server that joins is listed before it serves, so the first waits are short.</summary>
    public static readonly IReadOnlyList<TimeSpan> Waits = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5)];

    /// <summary>The wait between the further tries of a server that has never answered since the console started, once <see cref="Waits"/> are spent.</summary>
    public static readonly TimeSpan NeverAnsweredWait = TimeSpan.FromMinutes(5);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    // the latest request of each server: an older listing of it that still waits gives way to a newer one
    private readonly ConcurrentDictionary<string, int> _requests = new(StringComparer.Ordinal);
    private CancellationToken _stopping;

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _stopping = stoppingToken;
        registry.Recorded += Request;
        stoppingToken.Register(() => registry.Recorded -= Request);
        foreach (var instance in registry.All()) Request(instance);
        return Task.CompletedTask;
    }

    /// <summary>Lists this server's operations now, on a thread of its own, and again later while it does not answer.</summary>
    public void Request(RegisteredInstance instance)
    {
        var request = _requests.AddOrUpdate(instance.InstanceId, 1, (_, n) => n + 1);
        _ = Task.Run(() => ListAsync(instance, request), CancellationToken.None);
    }

    [DbDataKit.Failures.FailureEdge("the listing of a server's operations")]
    private async Task ListAsync(RegisteredInstance instance, int request)
    {
        for (var tries = 0; ; tries++)
        {
            if (_stopping.IsCancellationRequested || _requests.TryGetValue(instance.InstanceId, out var latest) && latest != request) return;
            try
            {
                if (await operations.ListAsync(instance, _stopping)) return;
            }
            catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                DbDataKit.Failures.FailureLog.Fail(log, ex, $"listing the operations of {instance.Name}", level: Microsoft.Extensions.Logging.LogLevel.Warning);
            }
            // past the first tries, only a server still known that has never answered is asked again: one that answered before keeps its list until an agent's call needs a newer one
            if (tries >= Waits.Count && (operations.HasAnswered(instance.InstanceId) || registry.Find(instance.InstanceId) is null)) return;
            try { await Task.Delay(tries < Waits.Count ? Waits[tries] : NeverAnsweredWait, _clock, _stopping); }
            catch (OperationCanceledException) { return; }
        }
    }
}
