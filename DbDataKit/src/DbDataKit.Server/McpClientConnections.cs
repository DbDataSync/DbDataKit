using DbDataKit.Agents;

namespace DbDataKit.Server;

/// <summary>Where an external model connection stands for the MCP clients registered through it.</summary>
public enum ExternalConnectionState
{
    /// <summary>The connection reads and is an external model connection: its clients' tokens sign in.</summary>
    Usable,

    /// <summary>There is no connection file of that name: the connection was removed, and so are its clients.</summary>
    Removed,

    /// <summary>The file is there but does not read, or is no longer an external model connection: its clients' calls are refused until it is one again.</summary>
    NotUsable,
}

/// <summary>
/// The external model connections MCP clients are registered through (connection files of kind <c>model-provider</c> with <c>provider: external</c>, read by <see cref="ConsoleModels"/>). Until access to
/// connections by role exists, every signed-in person may use every one that reads. Removing a connection removes every client registered through it and revokes their tokens, whether it was removed on the
/// console's screens or its file was deleted by hand (then at the next call of one of its clients). Design: docs/agent-tools.md#mcp-clients
/// </summary>
public sealed class McpClientConnections(ConsoleModels models, ConsoleConnections connections, ConsoleAgents agents, HomeAccessTokens home)
{
    /// <summary>The external model connections a person may register a client through, by name: today every one that reads.</summary>
    public IReadOnlyList<ModelProviderDefinition> Available() =>
        [.. models.ReadProviders().Where(p => p.Result.Ok && p.Result.Definition!.IsExternal).Select(p => p.Result.Definition!).OrderBy(d => d.Name, StringComparer.Ordinal)];

    /// <summary>Where the connection <paramref name="name"/> stands for its clients.</summary>
    public ExternalConnectionState StateOf(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !ConsoleConnections.IsName(name) || !File.Exists(connections.FileOf(name))) return ExternalConnectionState.Removed;
        return Available().Any(d => d.Name == name) ? ExternalConnectionState.Usable : ExternalConnectionState.NotUsable;
    }

    /// <summary>
    /// Removes every client registered through <paramref name="name"/> and revokes their tokens, here and at the identity home, with one entry in the agents' record per client; returns how many were removed.
    /// </summary>
    public async Task<int> RemoveClientsOf(string name, string actor, CancellationToken ct = default)
    {
        var clients = agents.Store.Clients(connectionName: name);
        var now = DateTimeOffset.UtcNow;
        var tokens = agents.Store.ClientTokens(clients.Select(c => c.Id)).Where(t => t.IsActiveAt(now)).Select(t => t.Id).ToList();
        var removed = agents.Store.RemoveClientsThrough(name);
        await home.RevokeAllAsync(tokens, ct);
        foreach (var client in removed)
            agents.Store.RecordAudit(null, null, "mcp-client-removed", client.Owner, "console", "1", "console", null, null,
                $"the MCP client '{client.Name}' was removed with the external model connection '{name}' ({actor}) and its tokens revoked");
        return removed.Count;
    }

    /// <summary>
    /// Acts on a connection whose file was deleted on the machine, found at the next call of one of its clients: removes its clients as <see cref="RemoveClientsOf"/> does and
    /// commits the deletion to the console's configuration in the console's own name, so the history shows the file gone and why. Returns how many clients were removed.
    /// </summary>
    public async Task<int> RemoveDeletedByHand(string name, CancellationToken ct = default)
    {
        var removed = await RemoveClientsOf(name, "its file was gone at the next call", ct);
        connections.Config?.Commit([connections.FileOf(name)], $"Remove the connection '{name}': its file was deleted on the machine, and its MCP clients with it", ConfigActor.Console);
        return removed;
    }
}
