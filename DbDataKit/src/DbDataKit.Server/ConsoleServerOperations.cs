using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using DbDataKit.Operations;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Server;

/// <summary>
/// The operations of the servers this console manages, as the console offers them to agents beside its own: each paired server lists its operations through the relay
/// (<see cref="ConsoleRelay.OperationsOfAsync"/>), and each one becomes a <see cref="RelayedOperation"/> named after its server (<c>package_publish_on_runner_east</c>). An agent's call of one runs
/// through the console's <see cref="OperationPipeline"/> (its needs, the agent data rules, the approval in the person's inbox, the audit) and is then sent to the server as the person, where the
/// server checks its needs again with the same code. A server's list is kept for a few minutes; a server that does not answer offers what it listed last, or nothing, and a description this console cannot read is left out and logged.
/// Design: docs/agent-tools.md#the-consoles-mcp-endpoint
/// </summary>
public sealed class ConsoleServerOperations(ConsoleInstances instances, ConsoleRelay relay, IUserAccounts users, ILogger<ConsoleServerOperations> logger, TimeProvider? clock = null)
{
    private static readonly TimeSpan Age = TimeSpan.FromMinutes(5);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, (IReadOnlyList<JsonObject> Descriptions, DateTimeOffset At)> _listed = new(StringComparer.Ordinal);

    // the server an operation's name ends with, to the instance it was listed by
    private readonly ConcurrentDictionary<string, string> _instances = new(StringComparer.Ordinal);

    /// <summary>Every paired server's operations, server by server in the order they were paired, each server's in the order it listed them.</summary>
    public async Task<IReadOnlyList<Operation>> AllAsync(CancellationToken cancellation)
    {
        var listed = new List<(RegisteredInstance Instance, IReadOnlyList<JsonObject> Descriptions)>();
        foreach (var instance in instances.Registry.All()) listed.Add((instance, await DescriptionsOfAsync(instance, cancellation)));
        return Build(listed, log: true);
    }

    /// <summary>
    /// The operations each paired server listed last, without asking any server: what an agent's definition is checked against and its screens describe. A server not asked yet in this process offers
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
            Roles = OperationEndpoints.RoleNames(relay.RolesHeldOn(instance, user.Id, user.Role)),
            Grants = OperationEndpoints.ProjectGrants(relay.ProjectRolesHeldOn(instance, user.Id, user.Role)),
        };
    }

    private async Task<IReadOnlyList<JsonObject>> DescriptionsOfAsync(RegisteredInstance instance, CancellationToken cancellation)
    {
        var now = _clock.GetUtcNow();
        var had = _listed.TryGetValue(instance.InstanceId, out var known);
        if (had && now - known.At < Age) return known.Descriptions;
        var (status, body) = await relay.OperationsOfAsync(instance, cancellation);
        if (status == 200 && body?[OperationDescriptions.OperationsProperty] is JsonArray listed)
        {
            IReadOnlyList<JsonObject> descriptions = [.. listed.OfType<JsonObject>()];
            _listed[instance.InstanceId] = (descriptions, now);
            return descriptions;
        }
        if (status == 404)
        {
            // a server that offers no operations (an older one, or one whose operations are still to come)
            _listed[instance.InstanceId] = ([], now);
            return [];
        }
        logger.LogWarning("{Server} did not list its operations (status {Status}); the console offers what it listed before, if anything", instance.Name, status);
        return had ? known.Descriptions : [];
    }

    /// <summary>
    /// Sends one call that the console's pipeline let through to the server, as the person the caller names, as that person is now, with the name of the MCP client an outside agent's call came
    /// through, or the model provider of the built-in agent's. The server's refusal or failure comes back as a failure of the operation, in the server's words.
    /// </summary>
    private async Task<JsonObject> SendAsync(string instanceId, string noun, string verb, OperationCaller caller, JsonObject input, CancellationToken cancellation)
    {
        if (instances.Registry.Find(instanceId) is not { } instance)
            throw new OperationFailedException($"The server that offered '{noun} {verb}' is no longer paired with this console. Nothing ran.") { Reason = OperationFailures.NotFound };
        if (users.Get(caller.Person) is not { Enabled: true } user)
            throw new OperationFailedException($"{caller.Person} cannot sign in to this console any more. Nothing ran.");
        // an outside agent's call names its MCP client to the server, and the built-in agent's the model provider that answered its turn, for the server's record only
        var client = caller.Connection == OperationConnection.McpClient ? caller.Via : null;
        var provider = caller.Connection == OperationConnection.EmbeddedAgent ? caller.Via : null;
        var (status, body) = await relay.CallOperationAsync(instance, user.Id, user.DisplayName, user.Role, noun, verb, input, cancellation, client, provider);
        if (status == 200 && body is JsonObject output) return output;
        var error = body?["error"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : $"{instance.Name} answered {status}.";
        throw new OperationFailedException(status == 502 ? error : $"{instance.Name}: {error}")
        {
            Reason = status switch { 404 => OperationFailures.NotFound, 409 => OperationFailures.Conflict, _ => null },
        };
    }
}
