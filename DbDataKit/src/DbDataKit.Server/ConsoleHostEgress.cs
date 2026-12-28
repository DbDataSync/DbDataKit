using System.Text.Json.Nodes;
using DbDataKit.Hosting.Startup;
using DbDataKit.Runner.Api;
using DbDataKit.Secrets.Store;
using DbDataKit.Web;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Server;

/// <summary>
/// Gives the host this console runs under the outbound list of each service beside it, and the console's own, for the egress sidecar to apply with the gateway network (the
/// host API's call <c>outbound</c>, which only the console's container may make, so no service widens what it reaches). A service beside the console
/// is a managed server the console calls at the service's own name (<c>https://runner:7840</c>); its list is the line <c>outbound:</c> of its settings
/// in the central repository: the Runner's <c>runner.yaml</c>, the Workspace's <c>workspace.yaml</c>, the Gateway's <c>gateway/outbound.yaml</c>. A Runner's list also names
/// the OpenBao nodes of its group's zones, where it reads its secrets. The console's own list is <c>outbound.yml</c> of its repository with the destinations it adds itself (the
/// servers it manages, the identity home, the telemetry endpoint), leaving out a service beside it, which it reaches over the networks between them. The console gives a list
/// after each pass over the servers' configuration when it differs from what it last gave, and every list once after it starts. A console outside a host gives nothing.
/// Design: docs/host-service.md#what-each-service-may-reach
/// </summary>
public sealed class ConsoleHostEgress(ConsoleConfigDistribution distribution, ConsoleInstances instances, ILogger<ConsoleHostEgress> log, string? endpoint = null, TimeSpan? wait = null,
    ConsoleSuiteTrust? trust = null, ConsoleSettings? settings = null, ConsoleOutboundParts? own = null)
{
    // the services whose settings hold an outbound list, with the file and its keys
    private static readonly (SuiteService Service, string File, string Format, IReadOnlyDictionary<string, GroupConfigKind> Keys)[] Listed =
    [
        (SuiteServices.Runner, RunnerGroupConfig.FileName, RunnerGroupConfig.Format, RunnerGroupConfig.Keys),
        (SuiteServices.Workspace, WorkspaceConfig.FileName, WorkspaceConfig.Format, WorkspaceConfig.Keys),
        (SuiteServices.Gateway, OutboundListFile.Gateway.FileName, OutboundListFile.Gateway.Format, OutboundListFile.Keys),
    ];

    private readonly string? _endpoint = endpoint ?? (Environment.GetEnvironmentVariable(HostApiProtocol.VariableName) is { Length: > 0 } e ? e : null);
    private readonly TimeSpan _wait = wait ?? TimeSpan.FromSeconds(5);
    // what the host was last given for each service, as text, so an unchanged list is not given again
    private readonly Dictionary<string, string> _given = new(StringComparer.Ordinal);

    /// <summary>
    /// The list of each service beside the console, by the service's short name: null entries when the service's own list allows every destination. A
    /// settings file that does not read leaves its service out, and says why in the log.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>?> Lists()
    {
        var lists = new Dictionary<string, IReadOnlyList<string>?>(StringComparer.Ordinal);
        foreach (var instance in instances.Registry.All())
        {
            var listed = Listed.FirstOrDefault(l => string.Equals(instance.Url.Host, l.Service.ShortName, StringComparison.OrdinalIgnoreCase));
            if (listed.File is null) continue;
            var (_, files) = distribution.ConfigFolderOf(instance.InstanceId);
            if (!files.TryGetValue(listed.File, out var text))
            {
                lists[listed.Service.ShortName] = null;
                continue;
            }
            var (values, problem) = GroupConfigFile.Parse(text, ConsoleConfigDistribution.FolderOf(instance.InstanceId) + listed.File, listed.Format, listed.Keys);
            if (problem is not null)
            {
                log.LogWarning("The host is not given the {Service}'s outbound list: {Problem}", listed.Service.ShortName, problem);
                continue;
            }
            var own = values.GetValueOrDefault(DbDataKit.Outbound.OutboundSettings.Key) as IReadOnlyList<string>;
            var vaults = listed.Service == SuiteServices.Runner ? VaultEntries(instance) : [];
            lists[listed.Service.ShortName] = vaults.Count == 0 ? own : [.. own ?? [], .. vaults.Where(v => own?.Contains(v) != true)];
        }
        if (Own() is var (has, entries) && has) lists[SuiteServices.Console.ShortName] = entries;
        return lists;
    }

    /// <summary>
    /// The console's own list: its entries and the destinations it adds itself, each as <c>tcp://host:port</c>, leaving out a service beside it (a host that is a service's own
    /// name). Null entries when its list allows every destination; nothing when the console was given no gate.
    /// </summary>
    private (bool Has, IReadOnlyList<string>? Entries) Own()
    {
        if (own is null) return (false, null);
        var configured = own.Gate.Configured;
        if (!configured.Restricted) return (true, null);
        var beside = SuiteServices.All.Select(s => s.ShortName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = own.Gate.Additions.Select(a => a.Destination).Where(d => !beside.Contains(d.Host)).Select(d => $"tcp://{d}");
        return (true, [.. configured.Entries, .. added.Where(a => !configured.Entries.Contains(a, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase)]);
    }

    /// <summary>
    /// The OpenBao nodes a Runner beside the console reads its secrets from: port 8200 of each node of its group's zones (of the one zone, when the policy
    /// names none). A node on the console's machine is this machine, which a service reaches at <c>host.internal</c>.
    /// Design: docs/vaults.md#a-zones-vault
    /// </summary>
    private List<string> VaultEntries(RegisteredInstance runner)
    {
        if (trust is null) return [];
        var (policy, _) = trust.Policy();
        var group = new DbDataKit.Trust.PeerSelector(DbDataKit.Trust.SuiteKinds.Runner, runner.Group ?? ServerGroup.Default);
        var console = settings?.Public.Host;
        return [.. policy.ZonesOrDefault.Where(z => policy.Zones.Count == 0 || z.Has(group)).Select(z => z.Keeps).Where(v => v.RunBySuite)
            .SelectMany(v => v.OnConsoleMachine ? [ThisMachine] : v.Nodes.Select(n => string.Equals(n.Machine, console, StringComparison.OrdinalIgnoreCase) ? ThisMachine : $"https://{n.Machine}:{DbDataKit.Trust.TrustZoneVault.ApiPort}"))
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private static readonly string ThisMachine = $"https://host.internal:{DbDataKit.Trust.TrustZoneVault.ApiPort}";

    /// <summary>Puts every server the console manages now on its own gate, in place of the ones it had, so a forgotten server leaves the list (<see cref="ConsoleOutbound.KeepManaged"/>).</summary>
    public void KeepManaged()
    {
        if (own is not null) ConsoleOutbound.KeepManaged(own.Gate, instances.Registry.All());
    }

    /// <summary>Gives the host each list that differs from what it was last given. Returns the host's answers; nothing outside a host.</summary>
    public async Task<IReadOnlyList<JsonObject>> GiveAsync(CancellationToken ct)
    {
        if (_endpoint is null) return [];
        var answers = new List<JsonObject>();
        foreach (var (service, entries) in Lists())
        {
            var text = entries is null ? "null" : string.Join("\n", entries);
            if (_given.TryGetValue(service, out var given) && given == text) continue;
            try
            {
                var answer = await Task.Run(() => HostApiProtocol.GiveOutbound(_endpoint, service, entries, _wait), ct);
                _given[service] = text;
                answers.Add(answer);
                if ((string?)answer["note"] is { } note) log.LogWarning("The host on the {Service}'s outbound list: {Note}", service, note);
            }
            catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or IOException or System.Net.Sockets.SocketException or TimeoutException)
            {
                // retry: the console gives the list again at its next pass
                log.LogWarning(ex, "The host could not be given the {Service}'s outbound list; the console tries again at its next pass", service);
            }
        }
        return answers;
    }
}
