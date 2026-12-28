using System.ComponentModel;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataKit.Outbound;

namespace DbDataKit.Web.Trust;

/// <summary>A destination the service added to its own list, with why.</summary>
public sealed record OutboundAdditionView(string Reason, string Destination);

/// <summary>
/// A service's outbound list as it is used now: whether the group's list limits the service, its entries (null when it has none, so it connects anywhere), the destinations this
/// instance added for its own work, and the service's connections the list leaves out or whose secret names another address.
/// </summary>
public sealed record OutboundShown(bool Restricted, IReadOnlyList<string>? Entries, IReadOnlyList<OutboundAdditionView> Additions, IReadOnlyList<OutboundConnectionProblem> Connections);

/// <summary>The input of <c>outbound show</c>.</summary>
public sealed record OutboundShowInput;

/// <summary>The input of <c>outbound check</c>.</summary>
public sealed record OutboundCheckInput(
    [property: Description("The entries of the list to check, each scheme://host[:port] such as https://api.example.com or tcp://db.internal:5432; null for no list (every destination).")] IReadOnlyList<string>? Entries);

/// <summary>The connections a list would cut off.</summary>
public sealed record OutboundCutOff(IReadOnlyList<OutboundConnectionProblem> CutOff);

/// <summary>The input of <c>outbound set</c>.</summary>
public sealed record OutboundSetInput(
    [property: Description("The entries of the list, each scheme://host[:port] such as https://api.example.com or tcp://db.internal:5432; an empty list for only the destinations the service adds itself; null removes the list, so the service connects anywhere.")] IReadOnlyList<string>? Entries,
    [property: Description("True to save a list that cuts off connections the service has; outbound check names them first.")] bool Confirm = false);

/// <summary>
/// The parts of editing an outbound list that the management API (<see cref="OutboundApi"/>) and the operations (<see cref="OutboundOperations"/>) share: reading the entries a
/// person gives, what the gate uses now, and their JSON.
/// </summary>
public static class OutboundListEdit
{
    /// <summary>The list the entries make: <see cref="OutboundList.Unrestricted"/> for null. A wrong entry throws <see cref="OutboundSettingsException"/> naming it.</summary>
    public static OutboundList Candidate(IReadOnlyList<string>? entries) => entries is null ? OutboundList.Unrestricted : OutboundList.Parse(entries, GroupOutboundList.Source);

    /// <summary>
    /// What <paramref name="gate"/> uses now, and the service's connections that do not fit: those <paramref name="flagged"/> holds from the service's last check when it is given, else those the list in
    /// use leaves out.
    /// </summary>
    public static OutboundShown Shown(OutboundGate gate, Func<OutboundList, IReadOnlyList<OutboundConnectionProblem>>? connections, Func<IReadOnlyList<OutboundConnectionProblem>>? flagged = null)
    {
        ArgumentNullException.ThrowIfNull(gate);
        var configured = gate.Configured;
        return new OutboundShown(configured.Restricted, configured.Restricted ? [.. configured.Entries] : null,
            [.. gate.Additions.Select(a => new OutboundAdditionView(a.Reason, a.Destination.ToString()))], flagged?.Invoke() ?? connections?.Invoke(gate.List) ?? []);
    }

    /// <summary>The JSON of the management API: <c>{"restricted", "entries", "additions": [{"reason", "destination"}], "connections"}</c>.</summary>
    public static JsonObject Json(OutboundShown shown)
    {
        ArgumentNullException.ThrowIfNull(shown);
        return new JsonObject
        {
            ["restricted"] = shown.Restricted,
            ["entries"] = shown.Entries is null ? null : new JsonArray([.. shown.Entries.Select(e => (JsonNode?)JsonValue.Create(e))]),
            ["additions"] = new JsonArray([.. shown.Additions.Select(a => (JsonNode?)new JsonObject { ["reason"] = a.Reason, ["destination"] = a.Destination })]),
            ["connections"] = Json(shown.Connections),
        };
    }

    /// <summary>The JSON of connections: <c>[{"connection", "destination", "problem"}]</c>.</summary>
    public static JsonArray Json(IEnumerable<OutboundConnectionProblem> problems) =>
        new([.. problems.Select(p => (JsonNode?)new JsonObject { ["connection"] = p.Connection, ["destination"] = p.Destination, ["problem"] = p.Problem })]);
}

/// <summary>What <see cref="OutboundOperations"/> needs from its service.</summary>
public sealed class OutboundOperationsOptions
{
    /// <summary>Stores the group's list (null: every destination) in the caller's name and returns it; a wrong entry throws <see cref="OutboundSettingsException"/>.</summary>
    public required Func<OperationCaller, IReadOnlyList<string>?, OutboundList> Save { get; init; }

    /// <summary>The service's connections that a list leaves out or whose secret does not match; null when the service has none to check.</summary>
    public Func<OutboundList, IReadOnlyList<OutboundConnectionProblem>>? Connections { get; init; }

    /// <summary>
    /// The connections the service flagged at its last check (<see cref="OutboundConnectionChecks.Current"/>), which also holds a secret that names another address than the one stored; shown in place of
    /// <see cref="Connections"/> of the list in use when it is set.
    /// </summary>
    public Func<IReadOnlyList<OutboundConnectionProblem>>? Flagged { get; init; }

    /// <summary>Called after a change was stored and the gate uses it (the service checks its connections again).</summary>
    public Action? Changed { get; init; }

    /// <summary>What the service calls itself in a sentence: <c>the Gateway</c>, <c>the console</c>.</summary>
    public required string Server { get; init; }
}

/// <summary>
/// A service's outbound list as operations: <c>outbound show</c> (viewer), <c>outbound check</c> and <c>outbound set</c> (administrator). They change the list the same way as the
/// service's settings screen: <c>set</c> checks every entry, refuses a list that cuts off a connection of the service unless <c>confirm</c> is true, stores the list and makes the gate use
/// it at once. The pipeline checks the role and records the call; nothing here compares one.
/// Design: Shared/src/DbDataKit.Outbound/README.md
/// </summary>
public sealed class OutboundOperations(OutboundGate gate, OutboundOperationsOptions options)
{
    private readonly Lock _saving = new();

    public Operation<OutboundShowInput, OutboundShown> Show => new("outbound", "show",
        $"Shows {options.Server}'s outbound list: the destinations its own process may connect to, those it added itself, and its connections the list leaves out", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(OutboundListEdit.Shown(gate, options.Connections, options.Flagged)))
    {
        Needs = [Need.OnServer(OperationRoles.Viewer)],
        Text = Words,
    };

    public Operation<OutboundCheckInput, OutboundCutOff> Check => new("outbound", "check",
        $"Names the connections of {options.Server} that a list would cut off; nothing is stored", EffectClass.OfflineOnly,
        (_, input, _) => Task.FromResult(new OutboundCutOff(options.Connections?.Invoke(Candidate(input.Entries)) ?? [])))
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        Text = cut => cut.CutOff.Count == 0 ? "The list cuts off no connection." : "The list would cut off:\n" + string.Join('\n', cut.CutOff.Select(c => $"  {c.Connection}: {c.Problem}")),
    };

    public Operation<OutboundSetInput, OutboundShown> Set => new("outbound", "set",
        $"Stores {options.Server}'s outbound list and uses it at once; a list that cuts off a connection is refused naming it unless confirm is true", EffectClass.RepoFilesOnly,
        (caller, input, _) =>
        {
            var candidate = Candidate(input.Entries);
            var cut = options.Connections?.Invoke(candidate) ?? [];
            if (cut.Count > 0 && !input.Confirm)
                throw new OperationFailedException($"This list would cut off {cut.Count} connection{(cut.Count == 1 ? "" : "s")} of {options.Server}: {string.Join(", ", cut.Select(c => c.Connection))}. Set confirm to save it anyway.")
                { Reason = OperationFailures.Conflict, Code = "cuts_off" };
            try
            {
                lock (_saving) gate.Replace(options.Save(caller, input.Entries));
            }
            catch (OutboundSettingsException ex) { throw new OperationFailedException(ex.Message, ex) { Code = "entry" }; }
            options.Changed?.Invoke();
            return Task.FromResult(OutboundListEdit.Shown(gate, options.Connections, options.Flagged));
        })
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        Text = Words,
    };

    /// <summary>The operations, in the order of the golden list.</summary>
    public IReadOnlyList<Operation> All => [Show, Check, Set];

    private static OutboundList Candidate(IReadOnlyList<string>? entries)
    {
        try { return OutboundListEdit.Candidate(entries); }
        catch (OutboundSettingsException ex) { throw new OperationFailedException(ex.Message, ex) { Code = "entry" }; }
    }

    private static string Words(OutboundShown shown) =>
        (!shown.Restricted ? "No outbound list: it connects anywhere."
            : shown.Entries!.Count == 0 ? "The outbound list is empty: it connects only to the destinations it adds itself."
            : "The outbound list:\n" + string.Join('\n', shown.Entries.Select(e => $"  {e}")))
        + (shown.Additions.Count == 0 ? "" : "\nAdded by the service:\n" + string.Join('\n', shown.Additions.Select(a => $"  {a.Destination} ({a.Reason})")))
        + (shown.Connections.Count == 0 ? "" : "\nConnections the list leaves out:\n" + string.Join('\n', shown.Connections.Select(c => $"  {c.Connection}: {c.Problem}")));
}
