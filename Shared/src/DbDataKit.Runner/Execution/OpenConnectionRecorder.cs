using DbDataKit.Connections;
using DbDataKit.Jobs;
using DbDataKit.Runner.Protocol.Server;

namespace DbDataKit.Runner.Execution;

/// <summary>
/// The slots of a run that is Unsandboxed (allowed), as the Runner resolves them, with a record of each open HTTP connection (<c>hosts.extra: ["*"]</c>) it hands the task: the first time a slot's grant carries one, <paramref name="given"/>
/// is called with the slot and the connection, so the run's log and the Runner's audit say the task was given a connection that reaches any address. The task opens such a connection in its own process whatever
/// <c>connections.allow_any_host</c> says, since it has the network anyway; the record is what makes that visible.
/// Design: docs/integrations.md#which-hosts-an-http-connection-may-reach
/// </summary>
internal sealed class OpenConnectionRecorder(ISlotResolver inner, Action<string, string> given) : ISlotResolver
{
    private readonly HashSet<string> _recorded = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, string> Handles(TaskRef task, IReadOnlyList<ConnectionSlot> slots) => inner.Handles(task, slots);

    public Task<IReadOnlyDictionary<string, string>> EnvironmentAsync(IReadOnlyDictionary<string, string> handles, IReadOnlyList<ConnectionSlot> slots, CancellationToken ct) =>
        inner.EnvironmentAsync(handles, slots, ct);

    public IReadOnlyDictionary<string, string> ReadLoginOnly(TaskRef task, IReadOnlyList<ConnectionSlot> slots) => inner.ReadLoginOnly(task, slots);

    public string? BindingOf(TaskRef task, string slot) => inner.BindingOf(task, slot);

    public Task<IReadOnlyDictionary<string, string>> EnvironmentAsync(IReadOnlyDictionary<string, string> handles, IReadOnlyList<ConnectionSlot> slots, IReadOnlyCollection<string> readLoginOnly, CancellationToken ct) =>
        inner.EnvironmentAsync(handles, slots, readLoginOnly, ct);

    public async Task<ConnectionGrant> ResolveAsync(string slot, string connection, string role, CancellationToken ct)
    {
        var grant = await inner.ResolveAsync(slot, connection, role, ct).ConfigureAwait(false);
        if (grant.HttpDefinition is { } text && IsOpen(text))
        {
            bool first;
            lock (_recorded) first = _recorded.Add(slot);
            if (first) given(slot, connection);
        }
        return grant;
    }

    public Task<IRunCredential?> CredentialAsync(TaskRef task, IReadOnlyDictionary<string, string> handles, CancellationToken ct) => inner.CredentialAsync(task, handles, ct);

    /// <summary>Whether the definition the grant carries is an open HTTP connection; a definition that does not load is not one (the task's own load of it fails).</summary>
    private static bool IsOpen(string definition) =>
        HttpHostList.IsOpenSpec(ConnectionDefinitionLoader.LoadConnectionOfAnyKind(definition).Definition?.Hosts);
}
