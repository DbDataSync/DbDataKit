using System.ComponentModel;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataKit.Trust;

namespace DbDataKit.Server;

/// <summary>An OpenBao node of a zone as the console knows it.</summary>
/// <param name="Machine">The machine whose host runs the node; its name in the zone's cluster too.</param>
/// <param name="Voter">False for a node that keeps a copy and answers reads but does not vote.</param>
/// <param name="ConsoleMachine">True when the node runs on the machine of the console.</param>
/// <param name="Joined">True when the machine's host has joined the console, or the machine is the console's own.</param>
public sealed record ZoneNode(
    [property: Description("The machine whose host runs the node, as it joined the console; also the node's name in its cluster.")] string Machine,
    [property: Description("False for a node that keeps a copy and answers reads but does not vote.")] bool Voter,
    [property: Description("True when the node runs on the console's own machine.")] bool ConsoleMachine,
    [property: Description("True when the machine's host has joined the console (the console's own machine always has).")] bool Joined);

/// <summary>A zone of the trust policy: its groups, the secrets its vault holds, where it keeps them and the zones it may copy them to.</summary>
public sealed record ZoneSummary(
    [property: Description("The zone's name.")] string Name,
    [property: Description("The groups of trusted suite peers in the zone, each kind/group.")] IReadOnlyList<string> Groups,
    [property: Description("The secrets the zone's vault holds: paths, a trailing * for every path that starts so.")] IReadOnlyList<string> Secrets,
    [property: Description("The zones it may copy secrets to.")] IReadOnlyList<string> CopyTo,
    [property: Description("Where it keeps its secrets: openbao (a cluster the suite runs), hashicorp-vault or azure-key-vault (the customer's own).")] string Provider,
    [property: Description("Its OpenBao nodes; none for a vault the customer runs.")] IReadOnlyList<ZoneNode> Nodes);

/// <summary>The zones, and why the policy file does not read when it does not (the zones are then those of the policy the peers hold).</summary>
public sealed record ZoneList(IReadOnlyList<ZoneSummary> Zones, string? Problem);

/// <summary>
/// The zones of the trust policy as an operation (<c>zone list</c>): the Trust policy screen's Zones section and an agent read the same answer. A zone
/// names its vault in <c>trust-policy.yaml</c>; this resolves what the file leaves implicit, the one zone <c>main</c> of a policy that names none and the
/// one node on the console's machine of a zone that names no node, and says whether each node's machine has joined the console. Reading it needs
/// <c>viewer</c>, as reading the policy does.
/// Design: docs/vaults.md#a-zones-vault
/// </summary>
public sealed class ZoneOperations(ConsoleSuiteTrust trust, ConsoleSettings settings, IServiceProvider services)
{
    public Operation<ServerListInput, ZoneList> List => new("zone", "list",
        "Lists the zones of the trust policy: their groups, the secrets each holds, where each keeps them (an OpenBao cluster the suite runs or the customer's own vault) and the machines of each zone's OpenBao nodes, with whether each machine has joined",
        EffectClass.OfflineOnly, (_, _, _) => Task.FromResult(Zones()));

    /// <summary>Every operation of the zones, in the order the golden list of tools has them.</summary>
    public IReadOnlyList<Operation> All => [List];

    /// <summary>The machines of the OpenBao nodes of every zone, the console's own for a zone that names none.</summary>
    public IReadOnlyList<string> VaultNodes() => [.. Zones().Zones.SelectMany(z => z.Nodes).Select(n => n.Machine).Distinct(StringComparer.OrdinalIgnoreCase)];

    private ZoneList Zones()
    {
        var (policy, problem) = trust.Policy();
        var console = settings.Public.Host.ToLowerInvariant();
        var joined = (services.GetService(typeof(ConsoleHosts)) as ConsoleHosts)?.List().Select(h => h.Machine).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        return new ZoneList([.. policy.ZonesOrDefault.Select(z =>
        {
            var vault = z.Keeps;
            IEnumerable<TrustVaultNode> nodes = vault.OnConsoleMachine ? [new TrustVaultNode(console)] : vault.Nodes;
            return new ZoneSummary(z.Name, [.. z.Groups.Select(g => g.ToString())], z.Secrets, z.CopyTo, vault.Provider,
                [.. nodes.Select(n =>
                {
                    var own = vault.OnConsoleMachine || string.Equals(n.Machine, console, StringComparison.OrdinalIgnoreCase);
                    return new ZoneNode(n.Machine, n.Voter, own, own || joined.Contains(n.Machine));
                })]);
        })], problem);
    }
}
