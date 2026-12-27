using DbDataKit.Config.Yaml;
using DbDataKit.Operations;
using DbDataKit.Runner.Api;
using DbDataKit.Serving;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Server;

/// <summary>
/// A link of a Runner group with a Gateway group as the console's configuration repository holds it, read back: the two groups, the registered server
/// of each, the address each side names of the other, and whether the trust policy allows the calls of the link.
/// </summary>
/// <param name="RunnerSide">The Runner group's <c>gateways</c> names the Gateway group.</param>
/// <param name="GatewaySide">The Gateway group's <c>gateway/link.yaml</c> names the Runner group.</param>
/// <param name="Allowed">The policy lets the Runner group call the Gateway group's areas of the link and the Gateway group call the Runner group's.</param>
/// <param name="Problem">What is wrong with the link, in words for the person; null when both sides and the rules are there.</param>
public sealed record GroupLink(string RunnerGroup, string GatewayGroup, RegisteredInstance? Runner, RegisteredInstance? Gateway, bool RunnerSide, bool GatewaySide, bool Allowed, string? Problem);

/// <summary>A Runner or Gateway group with no partner group, and the warning Monitoring shows of it.</summary>
public sealed record UnlinkedGroup(RegisteredInstance Server, string Warning);

/// <summary>What writing or removing a link changed: the files of the repository, the policy rules added or removed, and the Runner group a Gateway group was linked with before, when a link moved it.</summary>
public sealed record LinkChange(IReadOnlyList<string> Files, IReadOnlyList<string> Rules, string? RunnerAddress, string? GatewayAddress, string? Replaced = null);

/// <summary>
/// The link of a Runner group with a Gateway group, as files in the console's configuration repository. The Runner group's <c>gateways</c>
/// (<c>runner.yaml</c>) names the Gateway group and its address, the Gateway group's <c>gateway/link.yaml</c> names the Runner group and its address,
/// and the trust policy has a rule for each direction: the Runner group may call the Gateway group in <c>data</c> (a data-change notice) and
/// <c>lineage</c>, and the Gateway group may call the Runner group in <c>runs</c> (asking it to run a task). A Gateway group is linked with one
/// Runner group; a Runner group may serve several Gateway groups. Nothing is sent to either server: each takes its folder on the console's next pass, and
/// every peer takes the policy the console then publishes, so each call of the link is checked against the policy like any other peer's call, and
/// removing a rule ends the calls it allowed.
/// Design: docs/suite-trust.md#a-runner-group-and-a-gateway-group
/// </summary>
public static class ConsoleLinks
{
    /// <summary>The areas of a Gateway a linked Runner group calls.</summary>
    public static IReadOnlyList<string> RunnerCalls { get; } = [GatewayPeerAreas.Data, GatewayPeerAreas.Lineage];

    /// <summary>The areas of a Runner a linked Gateway group calls.</summary>
    public static IReadOnlyList<string> GatewayCalls { get; } = [RunnerPeerAreas.Runs];

    private static string RunnerFile(RegisteredInstance runner) => ConsoleConfigDistribution.FolderOf(runner.InstanceId) + RunnerGroupConfig.FileName;

    private static string GatewayFile(RegisteredInstance gateway) => ConsoleConfigDistribution.FolderOf(gateway.InstanceId) + GatewayLinkConfig.FileName;

    /// <summary>The address one side of a link names of the other (<c>gateway/edge https://gw.example.com:7810</c>).</summary>
    public static string AddressOf(RegisteredInstance server) => AddressAt(server, server.Url);

    /// <summary>
    /// The entries a Runner group's <c>gateways</c> names a Gateway group by: one for each instance of the group, the first instance's first, so the
    /// Runner reaches any instance that answers.
    /// </summary>
    public static IReadOnlyList<string> AddressesOf(RegisteredInstance server) => [.. server.Addresses.Select(a => AddressAt(server, a))];

    private static string AddressAt(RegisteredInstance server, Uri address) =>
        new SuiteAddress(server.Kind, GroupOf(server), new Uri(RegisteredInstance.Authority(address) + "/")).ToString();

    private static string GroupOf(RegisteredInstance server) => server.Group is { Length: > 0 } group ? group
        : throw new OperationFailedException($"A link names both servers' groups, and {server.Name} has none; join it again with a token, which names its group.");

    /// <summary>Whether <paramref name="server"/> is a server whose group a link pairs: a Runner or a Gateway with a group.</summary>
    public static bool Links(RegisteredInstance server) => server.Group is { Length: > 0 } && server.Kind is SuiteKinds.Runner or SuiteKinds.Gateway;

    /// <summary>
    /// Writes the link of <paramref name="runner"/>'s group with <paramref name="gateway"/>'s group into the repository at <paramref name="directory"/>.
    /// When the Gateway group was linked with another Runner group, that link is removed first, rules included. <paramref name="all"/> are the
    /// registered servers, to find that Runner group's files.
    /// </summary>
    public static LinkChange Write(string directory, RegisteredInstance runner, RegisteredInstance gateway, IReadOnlyList<RegisteredInstance> all)
    {
        if (runner.Kind != SuiteKinds.Runner || gateway.Kind != SuiteKinds.Gateway)
            throw new OperationFailedException($"A link pairs a Runner group with a Gateway group; {runner.Name} is a {runner.Kind} and {gateway.Name} is a {gateway.Kind}.");
        var (from, to) = (GroupOf(runner), GroupOf(gateway));
        var files = new List<string>();
        var rules = new List<string>();
        string? replaced = null;
        foreach (var before in GatewayNames(directory, gateway).Select(a => a.Group).Distinct(StringComparer.Ordinal).Where(g => g != from).ToList())
        {
            replaced = before;
            if (FindGroup(all, SuiteKinds.Runner, before) is { } old) Track(files, SetGateways(directory, old, gateway, add: false));
            // the rules of the old pair go; the answer names only the rules the new pair adds
            Track(files, RemoveRules(directory, before, to, []));
        }

        var runnerAddress = AddressOf(runner);
        var gatewayAddress = AddressOf(gateway);
        Track(files, SetGateways(directory, runner, gateway, add: true));
        var held = RunnerInstances(directory, gateway);
        Track(files, SetRunners(directory, gateway, [runnerAddress]));
        Track(files, SetGatewayOutbound(directory, gateway, held, RunnerInstances(directory, gateway)));
        Track(files, EnsureRule(directory, new PeerSelector(SuiteKinds.Runner, from), new PeerSelector(SuiteKinds.Gateway, to), RunnerCalls, rules));
        Track(files, EnsureRule(directory, new PeerSelector(SuiteKinds.Gateway, to), new PeerSelector(SuiteKinds.Runner, from), GatewayCalls, rules));
        return new LinkChange(files, rules, runnerAddress, gatewayAddress, replaced);
    }

    /// <summary>Removes the link of <paramref name="runner"/>'s group with <paramref name="gateway"/>'s group: both sides' entries and the policy's rules for the pair.</summary>
    public static LinkChange Remove(string directory, RegisteredInstance runner, RegisteredInstance gateway)
    {
        var (from, to) = (GroupOf(runner), GroupOf(gateway));
        var files = new List<string>();
        var rules = new List<string>();
        Track(files, SetGateways(directory, runner, gateway, add: false));
        if (GatewayNames(directory, gateway).Any(a => a.Group == from))
        {
            var held = RunnerInstances(directory, gateway);
            Track(files, SetRunners(directory, gateway, []));
            Track(files, SetGatewayOutbound(directory, gateway, held, []));
        }
        Track(files, RemoveRules(directory, from, to, rules));
        return new LinkChange(files, rules, null, null);
    }

    /// <summary>Removes every link of <paramref name="server"/>'s group, for a server the console forgets; nothing for a server whose group a link does not pair.</summary>
    public static LinkChange RemoveAll(string directory, RegisteredInstance server, IReadOnlyList<RegisteredInstance> all)
    {
        if (!Links(server)) return new LinkChange([], [], null, null);
        var files = new List<string>();
        var rules = new List<string>();
        foreach (var link in Read(directory, all).Links.Where(l => server.Kind == SuiteKinds.Runner ? l.RunnerGroup == server.Group : l.GatewayGroup == server.Group))
        {
            var runner = link.Runner ?? (server.Kind == SuiteKinds.Runner ? server : null);
            var gateway = link.Gateway ?? (server.Kind == SuiteKinds.Gateway ? server : null);
            if (runner is not null && gateway is not null)
            {
                var removed = Remove(directory, runner, gateway);
                foreach (var f in removed.Files) Track(files, f);
                rules.AddRange(removed.Rules);
            }
            else Track(files, RemoveRules(directory, link.RunnerGroup, link.GatewayGroup, rules));
        }
        return new LinkChange(files, rules, null, null);
    }

    /// <summary>
    /// The links the repository holds among <paramref name="all"/> registered servers, each read from both sides and the policy, and the Runner and
    /// Gateway groups that have no partner.
    /// </summary>
    public static (IReadOnlyList<GroupLink> Links, IReadOnlyList<UnlinkedGroup> Unlinked) Read(string directory, IReadOnlyList<RegisteredInstance> all)
    {
        var policy = PolicyIn(directory);
        var pairs = new SortedDictionary<(string Runner, string Gateway), (bool RunnerSide, bool GatewaySide)>();
        foreach (var runner in all.Where(s => s.Kind == SuiteKinds.Runner && Links(s)))
            foreach (var address in RunnerNames(directory, runner))
                pairs[(runner.Group!, address.Group)] = (true, pairs.GetValueOrDefault((runner.Group!, address.Group)).GatewaySide);
        foreach (var gateway in all.Where(s => s.Kind == SuiteKinds.Gateway && Links(s)))
            foreach (var group in GatewayNames(directory, gateway).Select(a => a.Group).Distinct(StringComparer.Ordinal))
                pairs[(group, gateway.Group!)] = (pairs.GetValueOrDefault((group, gateway.Group!)).RunnerSide, true);

        var links = pairs.Select(p =>
        {
            var (r, g) = p.Key;
            var allowed = Allows(policy, r, g);
            var runner = FindGroup(all, SuiteKinds.Runner, r);
            var gateway = FindGroup(all, SuiteKinds.Gateway, g);
            string? problem = runner is null ? $"The Runner group {r} is not registered here; the Gateway group {g} names it."
                : gateway is null ? $"The Gateway group {g} is not registered here; the Runner group {r} names it."
                : !p.Value.RunnerSide ? $"The Runner group {r}'s settings do not name the Gateway group {g}, so it tells it of no changed data. Link them again on the Servers page."
                : !p.Value.GatewaySide ? $"The Gateway group {g}'s settings do not name the Runner group {r}, so it cannot ask it to run a task. Link them again on the Servers page."
                : !allowed ? $"The trust policy has no rule for the link of Runner group {r} and Gateway group {g}, so their calls are refused. Link them again, or add the rules on the Trust policy screen."
                : null;
            return new GroupLink(r, g, runner, gateway, p.Value.RunnerSide, p.Value.GatewaySide, allowed, problem);
        }).ToList();

        var unlinked = new List<UnlinkedGroup>();
        foreach (var server in all.Where(Links).GroupBy(s => (s.Kind, s.Group)).Select(g => g.First()).OrderBy(s => s.Kind, StringComparer.Ordinal).ThenBy(s => s.Name, StringComparer.Ordinal))
        {
            var partnered = links.Any(l => server.Kind == SuiteKinds.Runner ? l.RunnerGroup == server.Group && l.Gateway is not null : l.GatewayGroup == server.Group && l.Runner is not null);
            if (partnered) continue;
            unlinked.Add(new UnlinkedGroup(server, server.Kind == SuiteKinds.Gateway
                ? $"The Gateway group {server.Group} is linked with no Runner group, so it cannot ask one to run a task and no Runner group tells it of changed data. Link it with a Runner group on the Servers page."
                : $"The Runner group {server.Group} is linked with no Gateway group, so it tells no Gateway of changed data. Link it with a Gateway group on the Servers page."));
        }
        return (links, unlinked);
    }

    /// <summary>
    /// The links the console makes by default when <paramref name="joined"/>'s group joins for the first time: a new Gateway group is linked with the
    /// Runner group that joined first; a new Runner group is linked with every Gateway group that has no Runner group. When the policy names zones, only
    /// groups that share a zone are linked. Each pair is (Runner, Gateway).
    /// </summary>
    public static IReadOnlyList<(RegisteredInstance Runner, RegisteredInstance Gateway)> Defaults(string directory, RegisteredInstance joined, IReadOnlyList<RegisteredInstance> all)
    {
        if (!Links(joined)) return [];
        var policy = PolicyIn(directory);
        var others = all.Where(s => Links(s) && s.InstanceId != joined.InstanceId).OrderBy(s => s.JoinedAt ?? DateTimeOffset.MaxValue).ThenBy(s => s.Name, StringComparer.Ordinal).ToList();
        if (joined.Kind == SuiteKinds.Gateway)
        {
            if (GatewayNames(directory, joined).Count > 0) return [];
            return others.FirstOrDefault(r => r.Kind == SuiteKinds.Runner && SharesZone(policy, r, joined)) is { } first ? [(first, joined)] : [];
        }
        return [.. others.Where(g => g.Kind == SuiteKinds.Gateway && GatewayNames(directory, g).Count == 0 && SharesZone(policy, joined, g)).Select(g => (joined, g))];
    }

    // with zones, a default link pairs only groups of a common zone; an install with no zones is one zone
    private static bool SharesZone(TrustPolicy policy, RegisteredInstance runner, RegisteredInstance gateway) =>
        policy.Zones.Count == 0 || policy.Zones.Any(z => z.Has(new PeerSelector(runner.Kind, runner.Group)) && z.Has(new PeerSelector(gateway.Kind, gateway.Group)));

    private static bool Allows(TrustPolicy policy, string runner, string gateway)
    {
        var r = SuiteName.Of(SuiteKinds.Runner, runner, "x");
        var g = SuiteName.Of(SuiteKinds.Gateway, gateway, "x");
        return RunnerCalls.All(a => policy.MayCall(r, g, a)) && GatewayCalls.All(a => policy.MayCall(g, r, a));
    }

    private static RegisteredInstance? FindGroup(IReadOnlyList<RegisteredInstance> all, string kind, string group) =>
        all.Where(s => s.Kind == kind && s.Group == group).OrderBy(s => s.JoinedAt ?? DateTimeOffset.MaxValue).FirstOrDefault();

    private static void Track(List<string> files, string? file)
    {
        if (file is not null && !files.Contains(file, StringComparer.Ordinal)) files.Add(file);
    }

    private static TrustPolicy PolicyIn(string directory)
    {
        var path = Path.Combine(directory, TrustPolicy.FileName);
        return File.Exists(path) ? ReadPolicy(File.ReadAllText(path)) : TrustPolicy.Empty;
    }

    private static TrustPolicy ReadPolicy(string text)
    {
        try { return TrustPolicy.Read(text, TrustPolicy.FileName); }
        catch (TrustPolicyException ex) { throw new OperationFailedException($"The trust policy does not read, so no link is read or written: {ex.Message}", ex); }
    }

    // the Gateway groups a Runner group's runner.yaml names
    private static IReadOnlyList<SuiteAddress> RunnerNames(string directory, RegisteredInstance runner)
    {
        var path = Path.Combine(directory, RunnerFile(runner));
        if (!File.Exists(path)) return [];
        var (values, _) = GroupConfigFile.Parse(File.ReadAllText(path), RunnerFile(runner), RunnerGroupConfig.Format, RunnerGroupConfig.Keys);
        return [.. (values.GetValueOrDefault(RunnerGroupConfig.GatewaysKey) as IReadOnlyList<string> ?? []).Select(e => SuiteAddress.Parse(e, SuiteKinds.Gateway).Address).OfType<SuiteAddress>()];
    }

    // the Runner group a Gateway group's gateway/link.yaml names
    private static IReadOnlyList<SuiteAddress> GatewayNames(string directory, RegisteredInstance gateway)
    {
        var path = Path.Combine(directory, GatewayFile(gateway));
        if (!File.Exists(path)) return [];
        var (values, _) = GroupConfigFile.Parse(File.ReadAllText(path), GatewayFile(gateway), GatewayLinkConfig.Format, GatewayLinkConfig.Keys);
        return GatewayLinkConfig.Addresses(values.GetValueOrDefault(GatewayLinkConfig.RunnersKey) as IReadOnlyList<string>);
    }

    // writes the address of each instance of the Gateway group into (or takes every entry of its group from) the Runner group's gateways, and keeps a limited outbound list in
    // step with them; the file's path when it changed
    private static string? SetGateways(string directory, RegisteredInstance runner, RegisteredInstance gateway, bool add)
    {
        var file = RunnerFile(runner);
        var path = Path.Combine(directory, file);
        if (!add && !File.Exists(path)) return null;
        var text = File.Exists(path) ? File.ReadAllText(path) : $"{GroupConfigFile.SchemaKey}: {RunnerGroupConfig.Format}\n";
        var (values, problem) = GroupConfigFile.Parse(text, file, RunnerGroupConfig.Format, RunnerGroupConfig.Keys);
        if (problem is not null) throw new OperationFailedException($"The Runner group's settings do not read, so the link is not changed: {problem}");
        var held = values.GetValueOrDefault(RunnerGroupConfig.GatewaysKey) as IReadOnlyList<string> ?? [];
        var group = GroupOf(gateway);
        var kept = held.Where(e => SuiteAddress.Parse(e, SuiteKinds.Gateway).Address?.Group != group).ToList();
        if (add) kept.AddRange(AddressesOf(gateway));
        var changed = false;
        if (!kept.SequenceEqual(held, StringComparer.OrdinalIgnoreCase))
        {
            if (values.ContainsKey(RunnerGroupConfig.GatewaysKey)) text = Edited(YamlEditor.Remove(text, RunnerGroupConfig.GatewaysKey, file), file);
            if (kept.Count > 0) text = Edited(YamlEditor.Set(text, RunnerGroupConfig.GatewaysKey, YamlValue.Raw(GroupConfigFile.ListLeaf(kept)), file), file);
            changed = true;
        }
        // a limited outbound list follows the Gateway group's instances, so the Runner and the host's egress sidecar let its notices through
        if (values.GetValueOrDefault(DbDataKit.Outbound.OutboundSettings.Key) is IReadOnlyList<string> outbound
            && OutboundFor(outbound, Instances(held, group), add ? [.. gateway.Addresses.Select(RegisteredInstance.Authority)] : [], file) is { } entries)
        {
            text = Edited(YamlEditor.Remove(text, DbDataKit.Outbound.OutboundSettings.Key, file), file);
            text = Edited(YamlEditor.Set(text, DbDataKit.Outbound.OutboundSettings.Key, YamlValue.Raw(GroupConfigFile.ListLeaf(entries)), file), file);
            changed = true;
        }
        if (!changed) return null;
        Write(path, text, RunnerGroupConfig.Check(text, file));
        return file;
    }

    // the addresses (https://host:port) a Runner group's gateways names the instances of one Gateway group at
    private static List<string> Instances(IEnumerable<string> gateways, string group) =>
        [.. gateways.Select(e => SuiteAddress.Parse(e, SuiteKinds.Gateway).Address).OfType<SuiteAddress>().Where(a => a.Group == group).Select(a => RegisteredInstance.Authority(a.Url))];

    /// <summary>
    /// A Runner group's limited outbound list after its link with a Gateway group changed: the entry of each instance it no longer names (<paramref name="before"/>, as the link
    /// wrote it) is taken out, and each instance it names now (<paramref name="now"/>) that the list does not already allow is added as <c>https://host:port</c>. An entry an
    /// administrator wrote in another form stays. Null when nothing changes.
    /// </summary>
    public static IReadOnlyList<string>? OutboundFor(IReadOnlyList<string> entries, IReadOnlyList<string> before, IReadOnlyList<string> now, string source, string list = "The Runner group's outbound list")
    {
        var gone = before.Where(b => !now.Contains(b, StringComparer.OrdinalIgnoreCase)).ToList();
        var result = entries.Where(e => !gone.Contains(e.TrimEnd('/'), StringComparer.OrdinalIgnoreCase)).ToList();
        foreach (var address in now)
        {
            DbDataKit.Outbound.OutboundList allowed;
            try { allowed = DbDataKit.Outbound.OutboundList.Parse(result, source); }
            catch (DbDataKit.Outbound.OutboundSettingsException ex) { throw new OperationFailedException($"{list} does not read, so the link is not changed: {ex.Message}", ex); }
            if (DbDataKit.Outbound.OutboundDestination.FromUri(new Uri(address)) is { } destination && !allowed.Allows(destination)) result.Add(address);
        }
        return result.SequenceEqual(entries, StringComparer.Ordinal) ? null : result;
    }

    // the addresses (https://host:port) the Gateway group's gateway/link.yaml names the Runner group's instances at
    private static List<string> RunnerInstances(string directory, RegisteredInstance gateway) =>
        [.. GatewayNames(directory, gateway).Select(a => RegisteredInstance.Authority(a.Url))];

    // keeps a limited outbound list of the Gateway group (gateway/outbound.yaml) in step with the Runner instances its link names, so the Gateway and
    // the host's egress sidecar let its run requests through; the file's path when it changed. A Gateway with no such file connects anywhere.
    private static string? SetGatewayOutbound(string directory, RegisteredInstance gateway, IReadOnlyList<string> before, IReadOnlyList<string> now)
    {
        var file = ConsoleConfigDistribution.FolderOf(gateway.InstanceId) + OutboundListFile.Gateway.FileName;
        var path = Path.Combine(directory, file);
        if (!File.Exists(path)) return null;
        var text = File.ReadAllText(path);
        var (held, problem) = OutboundListFile.Gateway.Read(text, file);
        if (problem is not null) throw new OperationFailedException($"The Gateway group's outbound list does not read, so the link is not changed: {problem}");
        if (held is null || OutboundFor(held, before, now, file, "The Gateway group's outbound list") is not { } entries) return null;
        text = Edited(YamlEditor.Remove(text, DbDataKit.Outbound.OutboundSettings.Key, file), file);
        text = Edited(YamlEditor.Set(text, DbDataKit.Outbound.OutboundSettings.Key, YamlValue.Raw(GroupConfigFile.ListLeaf(entries)), file), file);
        Write(path, text, OutboundListFile.Gateway.Check(text, file));
        return file;
    }

    // sets the Runner group's addresses in the Gateway group's gateway/link.yaml (none removes the file's list); the file's path when it changed
    private static string? SetRunners(string directory, RegisteredInstance gateway, IReadOnlyList<string> entries)
    {
        var file = GatewayFile(gateway);
        var path = Path.Combine(directory, file);
        if (entries.Count == 0 && !File.Exists(path)) return null;
        var text = File.Exists(path) ? File.ReadAllText(path) : $"{GroupConfigFile.SchemaKey}: {GatewayLinkConfig.Format}\n";
        var (values, problem) = GroupConfigFile.Parse(text, file, GatewayLinkConfig.Format, GatewayLinkConfig.Keys);
        if (problem is not null) throw new OperationFailedException($"The Gateway group's link does not read, so it is not changed: {problem}");
        var held = values.GetValueOrDefault(GatewayLinkConfig.RunnersKey) as IReadOnlyList<string> ?? [];
        if (held.SequenceEqual(entries, StringComparer.OrdinalIgnoreCase) && File.Exists(path)) return null;
        if (values.ContainsKey(GatewayLinkConfig.RunnersKey)) text = Edited(YamlEditor.Remove(text, GatewayLinkConfig.RunnersKey, file), file);
        if (entries.Count > 0) text = Edited(YamlEditor.Set(text, GatewayLinkConfig.RunnersKey, YamlValue.Raw(GroupConfigFile.ListLeaf(entries)), file), file);
        Write(path, text, GatewayLinkConfig.Check(text, file));
        return file;
    }

    // adds the rule that lets caller call service in areas, unless the policy allows it already; the policy's path when it changed
    private static string? EnsureRule(string directory, PeerSelector caller, PeerSelector service, IReadOnlyList<string> areas, List<string> added)
    {
        var path = Path.Combine(directory, TrustPolicy.FileName);
        var text = File.Exists(path) ? File.ReadAllText(path) : $"schema: {TrustPolicy.Schema}\n";
        var policy = PolicyIn(directory);
        var (c, s) = (SuiteName.Of(caller.Kind, caller.Group, "x"), SuiteName.Of(service.Kind, service.Group, "x"));
        if (areas.All(a => policy.MayCall(c, s, a))) return null;
        var rule = $"{{ caller: {caller}, call: {service}, areas: [{string.Join(", ", areas)}] }}";
        text = policy.Rules.Count == 0 && !text.Split('\n').Any(l => l.StartsWith("rules:", StringComparison.Ordinal))
            ? text.TrimEnd('\n') + $"\nrules:\n  - {rule}\n"
            : Edited(YamlEditor.Insert(text, "rules", YamlValue.Raw(rule), file: TrustPolicy.FileName), TrustPolicy.FileName);
        WritePolicy(path, text);
        added.Add(rule);
        return TrustPolicy.FileName;
    }

    // removes every rule by which one group of the pair calls the other; the policy's path when it changed
    private static string? RemoveRules(string directory, string runner, string gateway, List<string> removed)
    {
        var path = Path.Combine(directory, TrustPolicy.FileName);
        if (!File.Exists(path)) return null;
        var (r, g) = (new PeerSelector(SuiteKinds.Runner, runner), new PeerSelector(SuiteKinds.Gateway, gateway));
        var text = File.ReadAllText(path);
        var changed = false;
        while (true)
        {
            var rules = ReadPolicy(text).Rules;
            var at = rules.ToList().FindIndex(x => (x.Caller == r && x.Call == g) || (x.Caller == g && x.Call == r));
            if (at < 0) break;
            var rule = rules[at];
            removed.Add($"{{ caller: {rule.Caller}, call: {rule.Call}{(rule.Areas is { } areas ? $", areas: [{string.Join(", ", areas)}]" : "")} }}");
            // the last rule takes the key with it: `rules:` with nothing under it does not read as a list
            text = Edited(YamlEditor.Remove(text, rules.Count == 1 ? "rules" : $"rules[{at}]", TrustPolicy.FileName), TrustPolicy.FileName);
            changed = true;
        }
        if (!changed) return null;
        WritePolicy(path, text);
        return TrustPolicy.FileName;
    }

    // the edited text is read again: a policy that would not read is never written
    private static void WritePolicy(string path, string text)
    {
        try { TrustPolicy.Read(text, TrustPolicy.FileName); }
        catch (TrustPolicyException ex) { throw new OperationFailedException($"The trust policy would not read after the change, so nothing is written: {ex.Message}", ex); }
        File.WriteAllText(path, text);
    }

    private static void Write(string path, string text, string? problem)
    {
        if (problem is not null) throw new OperationFailedException($"The link would leave a file that does not read, so nothing is written: {problem}");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static string Edited(EditResult edit, string file) =>
        edit.Text ?? throw new OperationFailedException($"{file} could not be changed for the link: {edit.Problem?.Message ?? "no reason given"}.");
}

/// <summary>
/// The console's links of Runner groups with Gateway groups (<see cref="ConsoleLinks"/>): each change committed to the configuration repository, then
/// the folders sent on the next pass and the policy published at once. A group is linked by default once the console has taken in its first server's
/// own files; forgetting a server removes its group's links. Changes are made one at a time, so a join and a person's link never write the same files together.
/// Design: docs/suite-trust.md#a-runner-group-and-a-gateway-group
/// </summary>
public sealed class ConsoleGroupLinks(ConsoleInstances instances, ConsoleConfigRepository config, ConsoleSuiteTrust trust, IServiceProvider services, ILogger<ConsoleGroupLinks>? log = null)
{
    private readonly Lock _lock = new();

    /// <summary>Links <paramref name="runner"/>'s group with <paramref name="gateway"/>'s group, in the name of the person who asked (or the console).</summary>
    public LinkChange Link(RegisteredInstance runner, RegisteredInstance gateway, ConfigActor? actor = null)
    {
        lock (_lock)
        {
            var change = ConsoleLinks.Write(config.Directory, runner, gateway, instances.Registry.All());
            Commit(change, $"Link Runner group {runner.Group} with Gateway group {gateway.Group}{(change.Replaced is { } was ? $" (it was linked with Runner group {was})" : "")}", actor);
            return change;
        }
    }

    /// <summary>Removes the link of <paramref name="runner"/>'s group with <paramref name="gateway"/>'s group.</summary>
    public LinkChange Unlink(RegisteredInstance runner, RegisteredInstance gateway)
    {
        lock (_lock)
        {
            var change = ConsoleLinks.Remove(config.Directory, runner, gateway);
            Commit(change, $"Unlink Runner group {runner.Group} from Gateway group {gateway.Group}", null);
            return change;
        }
    }

    /// <summary>The links and the groups with no partner, as the repository holds them now.</summary>
    public (IReadOnlyList<GroupLink> Links, IReadOnlyList<UnlinkedGroup> Unlinked) Read() => ConsoleLinks.Read(config.Directory, instances.Registry.All());

    /// <summary>
    /// Links the group of a server whose own files the console has just taken in for the first time (the server joined): the links its group already
    /// has are written again, since its own files may have replaced its side of them, then the group is linked with its default partners
    /// (<see cref="ConsoleLinks.Defaults"/>) when <paramref name="defaults"/> is set: the console had no folder of the group before. A link that cannot be written (a policy that does not read) is logged and left out: the join stands, and
    /// Monitoring shows the group with no partner.
    /// </summary>
    public IReadOnlyList<LinkChange> LinkJoined(RegisteredInstance joined, bool defaults = true)
    {
        var made = new List<LinkChange>();
        if (!ConsoleLinks.Links(joined)) return made;
        lock (_lock)
        {
            try
            {
                var all = instances.Registry.All();
                var own = ConsoleLinks.Read(config.Directory, all).Links
                    .Where(l => l.Runner is not null && l.Gateway is not null && (joined.Kind == DbDataKit.Trust.SuiteKinds.Runner ? l.RunnerGroup : l.GatewayGroup) == joined.Group)
                    .Select(l => (l.Runner!, l.Gateway!));
                foreach (var (runner, gateway) in own.Concat(defaults ? ConsoleLinks.Defaults(config.Directory, joined, all) : []).ToList())
                {
                    var change = ConsoleLinks.Write(config.Directory, runner, gateway, instances.Registry.All());
                    Commit(change, $"Link Runner group {runner.Group} with Gateway group {gateway.Group}: {joined.Name} joined", ConfigActor.Console);
                    if (change.Files.Count > 0) made.Add(change);
                }
            }
            catch (OperationFailedException ex)
            {
                // recovery: the server stays joined with its group unlinked; Monitoring warns of a group with no partner, and a person links it
                log?.LogWarning(ex, "{Server} joined, and its group could not be linked: {Reason}", joined.Name, ex.Message);
            }
        }
        return made;
    }

    /// <summary>
    /// Writes the links of a Gateway group again after an instance of it joined or was forgotten, so each linked Runner group's <c>gateways</c> lists the
    /// group's instances as the registry has them now. Nothing for a server that is not a Gateway or whose group has no link. A link that cannot be
    /// written is logged and left: the join or the removal stands, and the Runner keeps calling the instances it had.
    /// </summary>
    public IReadOnlyList<LinkChange> InstancesChanged(string instanceId)
    {
        var made = new List<LinkChange>();
        lock (_lock)
        {
            var all = instances.Registry.All();
            if (all.FirstOrDefault(i => i.InstanceId == instanceId) is not { Kind: DbDataKit.Trust.SuiteKinds.Gateway } gateway || !ConsoleLinks.Links(gateway)) return made;
            try
            {
                foreach (var runner in ConsoleLinks.Read(config.Directory, all).Links.Where(l => l.GatewayGroup == gateway.Group && l.RunnerSide && l.Runner is not null).Select(l => l.Runner!).ToList())
                {
                    var change = ConsoleLinks.Write(config.Directory, runner, gateway, all);
                    Commit(change, $"Link Runner group {runner.Group} with the instances of Gateway group {gateway.Group}", ConfigActor.Console);
                    if (change.Files.Count > 0) made.Add(change);
                }
            }
            catch (OperationFailedException ex)
            {
                // recovery: the Runner group keeps the addresses it had; linking the groups again on the Servers page writes them
                log?.LogWarning(ex, "The instances of {Server} changed, and its links could not be written again: {Reason}", gateway.Name, ex.Message);
            }
        }
        return made;
    }

    /// <summary>
    /// Removes every link of the group of <paramref name="server"/>, which the console forgot; <paramref name="all"/> are the servers registered before it
    /// was forgotten. A link that cannot be removed (a policy that does not read) is logged and left: the server stays forgotten, and Monitoring names the link.
    /// </summary>
    public LinkChange Forgotten(RegisteredInstance server, IReadOnlyList<RegisteredInstance> all)
    {
        lock (_lock)
        {
            try
            {
                var change = ConsoleLinks.RemoveAll(config.Directory, server, all);
                Commit(change, $"Remove the links of {server.Kind} group {server.Group}: {server.Name} was forgotten", null);
                return change;
            }
            catch (OperationFailedException ex)
            {
                // recovery: the server stays forgotten and the link is left; Monitoring names the link
                log?.LogWarning(ex, "{Server} was forgotten, and its group's links could not be removed: {Reason}", server.Name, ex.Message);
                return new LinkChange([], [], null, null);
            }
        }
    }

    private void Commit(LinkChange change, string message, ConfigActor? actor)
    {
        if (change.Files.Count == 0) return;
        // the change names its files from the repository's root, as the commit history shows them
        config.Commit([.. change.Files.Select(f => Path.Combine(config.Directory, f.Replace('/', Path.DirectorySeparatorChar)))], message, actor);
        // the groups get their folders on the next pass, and every peer the new policy now
        (services.GetService(typeof(ConsoleConfigDistributionService)) as ConsoleConfigDistributionService)?.Request();
        if (change.Files.Contains(DbDataKit.Trust.TrustPolicy.FileName)) trust.Republish();
    }
}
