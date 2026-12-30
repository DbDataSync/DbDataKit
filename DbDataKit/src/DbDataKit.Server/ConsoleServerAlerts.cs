using System.Text.Json.Nodes;
using DbDataKit.Delivery;
using DbDataKit.Runner.Api;
using DbDataKit.State;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>Whether a Runner or a Gateway can send its own alerts with what it has now, and if not, why.</summary>
public sealed record ServerAlertState(string Server, string Name, bool Ready, IReadOnlyList<string> Problems);

/// <summary>
/// Gives each Runner and Gateway what it sends its own alerts with while the console is down: the folder <c>alerting/</c> in its configuration folder (<see cref="ServerAlertFolder"/>: the rules
/// that are on and the channels they name) and, through the same hand-over as for a slot (<c>PUT /api/v1/connection-copies/&lt;name&gt;</c>), a copy of each connection those channels use and of the
/// vault connections they read. Secrets are never copied. The console keeps a copy it sent up to date, except one a package slot uses, which changes only when a person sends it again.
/// Design: docs/alerts.md#what-a-runner-and-a-gateway-keep
/// </summary>
public sealed class ConsoleServerAlerts(ConsoleConfigRepository config, ConsoleInstances instances, ConsoleSettings settings, ConsoleBindings bindings, ConsoleConnections connections,
    ConsoleDelivery delivery, ConsoleRelay relay, ILogger<ConsoleServerAlerts> log)
{
    private const string CopiesPath = "/api/v1/connection-copies";

    private readonly object _lock = new();
    private readonly ConsoleAlertRules rules = new(settings.Volume);

    /// <summary>
    /// Writes the folder of every registered Runner and Gateway and commits what changed; a server that joined since the last change gets its folder here. Called before each pass of the
    /// configuration's distribution. While the rules or the bindings do not read, the servers keep what they have.
    /// </summary>
    public void KeepCopies()
    {
        lock (_lock)
        {
            var written = new List<string>();
            foreach (var server in Servers())
            {
                if (PlanFor(server) is not { } plan) return;
                written.AddRange(Write(Path.Combine(config.Directory, ConsoleConfigRepository.ServersFolder.TrimEnd('/'), server.InstanceId), plan.Files));
            }

            if (written.Count > 0) config.Commit(written, "Copy the alert settings into the servers' configuration folders", ConfigActor.Console);
        }
    }

    /// <summary>Puts on <paramref name="server"/> the connections its alert channels use that it does not hold, or holds an older copy of that no package slot uses.</summary>
    public async Task HandOverAsync(RegisteredInstance server, CancellationToken ct)
    {
        if (server.Kind is not (SuiteKinds.Runner or SuiteKinds.Gateway) || PlanFor(server) is not { Connections.Count: > 0 } plan) return;
        if (await HeldAsync(server, ct) is not { } held) return;
        foreach (var name in Needed(plan))
        {
            if (TextOf(name) is not { } text) continue;
            if (held.TryGetValue(name, out var copy) && ((string?)copy["version"] == ConnectionCopyVersion.Of(text) || UsedBySlots(name, held))) continue;
            var (status, answer) = await relay.CallAsConsoleAsync(server, ServerRole.Admin, HttpMethod.Put, $"{CopiesPath}/{Uri.EscapeDataString(name)}", new { definition = text }, ct);
            if (status != 200) log.LogWarning("{Server} did not take the connection {Connection} for its alerts: {Status} {Answer}", server.Name, name, status, (string?)answer?["error"]);
        }
    }

    /// <summary>
    /// For each Runner and Gateway that a rule that is on applies to: whether what it holds lets it send. <paramref name="folders"/> is where each server stands with its configuration folder.
    /// </summary>
    public async Task<IReadOnlyList<ServerAlertState>> StatusAsync(IReadOnlyList<ServerConfigCopy> folders, CancellationToken ct)
    {
        var states = await Task.WhenAll(Servers().Select(async server =>
        {
            if (PlanFor(server) is not { } plan || (plan.Files.Count == 0 && plan.Problems.Count == 0)) return null;
            var problems = plan.Problems.ToList();
            var folder = folders.FirstOrDefault(f => f.Server == server.InstanceId);
            if (folder is { Reachable: false }) problems.Add("It does not answer the console: it sends with what it last received.");
            else
            {
                if (folder is { Behind: true }) problems.Add("It holds an older copy of its configuration folder, so it may send by old rules.");
                if (plan.Connections.Count > 0) await CheckCopiesAsync(server, plan, problems, ct);
            }

            return new ServerAlertState(server.InstanceId, server.Name, problems.Count == 0, problems);
        }));
        return [.. states.OfType<ServerAlertState>().OrderBy(s => s.Name, StringComparer.Ordinal)];
    }

    private async Task CheckCopiesAsync(RegisteredInstance server, ServerAlertPlan plan, List<string> problems, CancellationToken ct)
    {
        if (await HeldAsync(server, ct) is not { } held)
        {
            problems.Add("It did not say which connections it holds.");
            return;
        }

        foreach (var name in Needed(plan))
        {
            if (!held.TryGetValue(name, out var copy))
            {
                problems.Add($"It holds no copy of the connection '{name}' yet.");
                continue;
            }

            if (TextOf(name) is { } text && (string?)copy["version"] != ConnectionCopyVersion.Of(text))
                problems.Add($"It holds an older copy of the connection '{name}'." + (UsedBySlots(name, held) ? " A package slot uses that copy, so press Send again on the Bindings page." : ""));
            if (copy["shadowed_by_file"]?.GetValue<bool>() == true) problems.Add($"Its own connections/{name}.yaml answers instead of the console's connection '{name}'.");
            foreach (var secret in (copy["secrets"] as JsonArray ?? []).OfType<JsonObject>().Where(s => s["resolves"]?.GetValue<bool>() == false))
                problems.Add($"It cannot read `{(string?)secret["reference"]}` of the connection '{name}': {(string?)secret["problem"]}");
            if ((string?)copy["refused"] is { } refused) problems.Add(refused);
        }
    }

    // a copy that a package slot reads, itself or through a vault it reads, is what runs there: the console does not replace it by itself
    private static bool UsedBySlots(string name, IReadOnlyDictionary<string, JsonObject> held) =>
        held.Values.Any(c => c["used_by"] is JsonArray { Count: > 0 } && ((string?)c["name"] == name || ((string?)c["definition"])?.Contains($"vault:{name}/", StringComparison.Ordinal) == true));

    // the copies the server holds by name, or null when it did not answer the read
    private async Task<IReadOnlyDictionary<string, JsonObject>?> HeldAsync(RegisteredInstance server, CancellationToken ct)
    {
        var (status, body) = await relay.CallAsConsoleAsync(server, ServerRole.Viewer, HttpMethod.Get, CopiesPath, null, ct);
        return status == 200 && body?["copies"] is JsonArray copies
            ? copies.OfType<JsonObject>().ToDictionary(c => (string?)c["name"] ?? "", StringComparer.Ordinal)
            : null;
    }

    // the vault connections first, so a server can read a reference the moment it has the connection that names it
    private IEnumerable<string> Needed(ServerAlertPlan plan) => plan.Connections.SelectMany(connections.VaultsNamedBy).Concat(plan.Connections).Distinct(StringComparer.Ordinal);

    private string? TextOf(string name) => ConsoleConnections.IsName(name) && connections.Find(name) is not null ? File.ReadAllText(connections.FileOf(name)) : null;

    private IEnumerable<RegisteredInstance> Servers() => instances.All().Where(i => i.Kind is SuiteKinds.Runner or SuiteKinds.Gateway);

    // what the server is given now; null while the rules or the bindings do not read
    private ServerAlertPlan? PlanFor(RegisteredInstance server)
    {
        var read = rules.Read();
        if (read is not { Ok: true, Rules: { } listed } || bindings.Read().Result.Bindings is not { } set)
        {
            log.LogWarning("The servers' alert settings are left as they are: {Problem}", read.Problem ?? $"{bindings.File} does not read");
            return null;
        }

        var channels = bindings.ReleaseChannels;
        var served = channels.Names.ToList();
        if (server.Kind == SuiteKinds.Runner)
        {
            var group = Path.Combine(config.Directory, ConsoleConfigRepository.ServersFolder.TrimEnd('/'), server.InstanceId, RunnerGroupConfig.FileName);
            if (File.Exists(group) && RunnerGroupConfig.NamedChannels(File.ReadAllText(group), $"The Runner {server.Name}'s runner.yaml") is { Count: > 0 } named) served = [.. named];
        }

        return ServerAlertFolder.Plan(listed, set, server.Kind == SuiteKinds.Runner ? ServerAlertFolder.RunnerKinds : ServerAlertFolder.GatewayKinds, served, channels,
            (channel, release) => delivery.Channels.Resolve(channel, release), connections.Find);
    }

    // the files of one server's folder made to be the wanted ones; returns the paths that changed, deleted ones included
    private static List<string> Write(string server, IReadOnlyDictionary<string, string> wanted)
    {
        var changed = new List<string>();
        var folder = Path.Combine(server, ServerAlertFolder.Folder.TrimEnd('/'));
        var keep = wanted.ToDictionary(f => Path.Combine(server, f.Key.Replace('/', Path.DirectorySeparatorChar)), f => f.Value, StringComparer.Ordinal);
        foreach (var file in Directory.Exists(folder) ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories) : [])
        {
            if (keep.ContainsKey(file)) continue;
            File.Delete(file);
            changed.Add(file);
        }

        foreach (var (file, text) in keep)
        {
            if (File.Exists(file) && File.ReadAllText(file) == text) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
            changed.Add(file);
        }

        return changed;
    }
}
