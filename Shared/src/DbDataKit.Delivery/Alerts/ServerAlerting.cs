using DbDataKit.Connections;
using DbDataKit.Config;
using DbDataKit.Config.Yaml;
using DbDataKit.Connections.Bindings;
using DbDataKit.Dialect;
using DbDataKit.Monitoring;
using DbDataKit.Secrets;
using DbDataKit.State;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Delivery;

/// <summary>What a server is given for its own alerts: the files of its <c>alerting/</c> folder, the connections its channels use and, for each rule it cannot send, why.</summary>
/// <param name="Files">The files of the folder, by path; empty when there is no rule it can send.</param>
/// <param name="Connections">The connections of the channels the copied rules name, handed to the server as the console hands it any connection.</param>
/// <param name="Problems">One line for each rule that is on and is not copied, naming the rule and why.</param>
public sealed record ServerAlertPlan(IReadOnlyDictionary<string, string> Files, IReadOnlyList<string> Connections, IReadOnlyList<string> Problems);

/// <summary>
/// The alert settings a Runner or a Gateway keeps in the folder <c>alerting/</c> of its configuration folder, so it sends its own alerts while the console is down: <c>alerting/alerts.yml</c>
/// (<c>alerts/1</c>, the rules of the kinds it raises) and <c>alerting/bindings.yml</c> (<c>bindings/1</c>, the delivery channels those rules name, with the entry of the release channel each rule
/// is sent in). The connections of those channels are not in the folder: the console hands the server a copy of each (<c>docs/channel-bindings.md</c>).
/// Design: docs/alerts.md#what-a-runner-and-a-gateway-keep
/// </summary>
public static class ServerAlertFolder
{
    public const string Folder = "alerting/";
    public const string AlertsFile = Folder + AlertRulesFile.FileName;
    public const string BindingsFile = Folder + BindingsLoader.FileName;

    /// <summary>The kinds of alert a Runner raises: its own failed runs and its links to the console.</summary>
    public static IReadOnlyList<string> RunnerKinds { get; } = [AlertKinds.FailedRun, AlertKinds.StaleLink];

    /// <summary>The kinds of alert a Gateway raises: its links to the console.</summary>
    public static IReadOnlyList<string> GatewayKinds { get; } = [AlertKinds.StaleLink];

    /// <summary>Why <paramref name="text"/>, the file <paramref name="path"/> of the folder, does not read, naming the file; null when it reads or is not a file of the folder.</summary>
    public static string? Check(string path, string text, ReleaseChannelList? channels = null)
    {
        if (path == AlertsFile) return AlertRulesFile.Load(text, path).Problem;
        if (path != BindingsFile) return null;
        var read = BindingsLoader.Load(text, path, channels);
        return read.Ok ? null : $"{path}: {string.Join(" ", read.Diagnostics.Where(d => d.Severity == ConfigSeverity.Error).Select(d => d.Line > 0 ? $"line {d.Line}: {d.Message}" : d.Message))}";
    }

    /// <summary>
    /// Why a server may not send through the connection <paramref name="connection"/>, or null when it may: it holds <c>vault:</c> references only. A server resolves the references itself, and a
    /// <c>secret:</c>, <c>env:</c> or <c>file:</c> reference would read whatever that server keeps under the same name, which could be an unrelated credential.
    /// </summary>
    public static string? Refusal(ConnectionDefinition connection)
    {
        var other = ConnectionSecretReferences.Of(connection).Where(r => !(SecretRef.TryParse(r.Reference, out var parsed) && parsed.Kind == SecretRefKind.Vault)).ToList();
        return other.Count == 0 ? null
            : $"The connection '{connection.Name}' has {string.Join(", ", other.Select(r => $"`{r.Path}: {r.Reference}`"))}. A channel that a Runner's or a Gateway's alert rule names holds `vault:` references only, in a zone those servers can read.";
    }

    /// <summary>
    /// What a server is given for the rules of <paramref name="kinds"/> that are on. A rule with no channel is copied as it is (the server's notification feed). A rule with a channel is copied only
    /// when the server serves the release channel it is sent in, the channel is bound there as <paramref name="resolve"/> answers (the console's own channels, so production's connection in
    /// another release channel needs the same confirmation) and its connection holds <c>vault:</c> references only; else it is left out with a line saying why.
    /// </summary>
    /// <param name="served">The release channels the server serves.</param>
    /// <param name="list">The install's channels list: the release channel of a rule that names none.</param>
    /// <param name="resolve">The console's channel for a delivery channel's name in a release channel.</param>
    /// <param name="definition">A connection of the console by name; null when there is none that reads.</param>
    public static ServerAlertPlan Plan(IReadOnlyList<AlertRule> rules, BindingSet bindings, IReadOnlyList<string> kinds, IReadOnlyCollection<string> served, ReleaseChannelList list,
        Func<string, string, ChannelResolution> resolve, Func<string, ConnectionDefinition?> definition)
    {
        var copied = new List<AlertRule>();
        var problems = new List<string>();
        var connections = new SortedSet<string>(StringComparer.Ordinal);
        var entries = new SortedDictionary<string, (Dictionary<string, IReadOnlyList<BindingEntry>> PerChannel, Dictionary<string, ProductionConfirmation> Confirmed)>(StringComparer.Ordinal);
        foreach (var rule in rules.Where(r => r.Written && r.Enabled && kinds.Contains(r.Kind)))
        {
            if (rule.Channel is null)
            {
                copied.Add(rule);
                continue;
            }

            string Why(string why) => $"{AlertKinds.Title(rule.Kind)}: not sent. {why}";
            if ((rule.ReleaseChannel ?? list.ChannelWhenNoneNamedOrNull()) is not { } release)
            {
                problems.Add(Why($"The rule names no release channel and the channels list has no channel '{ReleaseChannelNames.Production}'."));
                continue;
            }

            if (!served.Contains(release, StringComparer.Ordinal))
            {
                problems.Add(Why($"It does not serve the release channel '{release}' that the rule is sent in."));
                continue;
            }

            var resolution = resolve(rule.Channel, release);
            if (resolution.Channel is null || resolution.Connection is not { } connection || definition(connection) is not { } defined)
            {
                problems.Add(Why(resolution.Problem ?? $"The channel '{rule.Channel}' cannot be used in the release channel '{release}'."));
                continue;
            }

            if (Refusal(defined) is { } refused)
            {
                problems.Add(Why(refused));
                continue;
            }

            var slot = bindings.OfKind(SlotKind.Delivery).First(s => string.Equals(s.Name, rule.Channel, StringComparison.OrdinalIgnoreCase));
            var bound = slot.Resolve(release);
            if (!entries.TryGetValue(slot.Name, out var entry)) entries[slot.Name] = entry = (new(StringComparer.Ordinal), new(StringComparer.Ordinal));
            entry.PerChannel[release] = [bound.Primary!];
            if (slot.ConfirmationOf(bound.From!) is { } confirmation) entry.Confirmed[release] = confirmation;
            connections.Add(connection);
            copied.Add(rule);
        }

        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (copied.Count > 0) files[AlertsFile] = AlertRulesFile.Write(copied);
        if (entries.Count > 0) files[BindingsFile] = BindingsWriter.Write(new BindingSet([.. entries.Select(e => new SlotBinding(SlotKind.Delivery, e.Key, e.Value.PerChannel, Confirmed: e.Value.Confirmed))]));
        return new ServerAlertPlan(files, [.. connections], problems);
    }
}

/// <summary>
/// A Runner's or a Gateway's own alerts, from its own state, through its own outbox and the delivery channels of its <see cref="ServerAlertFolder"/>, each with the connection the server holds: each instance raises its own stale links to the
/// console, and the group's leading instance raises what the group's run history says failed. Its sender takes only the messages of server alerts, so it leaves an outbox's other messages to
/// whoever has their channels.
/// Design: docs/alerts.md
/// </summary>
/// <param name="directory">The folder that holds <c>alerting/</c>: a Runner's volume, a Gateway's configuration folder.</param>
/// <param name="state">The server's state database, with the <c>delivery</c>, <c>payloads</c> and <c>notifications</c> modules.</param>
/// <param name="service">The service's kind (<c>runner</c>, <c>gateway</c>), which the alert state is kept under.</param>
/// <param name="instance">This instance's id, for the alerts that are one instance's own (a link).</param>
/// <param name="kinds">The kinds this service raises.</param>
/// <param name="links">The instance's link health.</param>
/// <param name="runs">What the group's run history says failed; null for a service that runs no tasks.</param>
/// <param name="leads">Whether this instance raises the group's alerts; every instance raises its own link's.</param>
/// <param name="connections">The text of the connection the server holds under a name (a copy the console handed it, or a file of its own), or null.</param>
public sealed class ServerAlerter
{
    private readonly string _directory;
    private readonly StateDatabase _state;
    private readonly ISecretResolver _resolver;
    private readonly TimeProvider _time;
    private readonly ILogger? _log;
    private readonly Func<bool> _leads;
    private readonly Action<string, int>? _outbound;
    private readonly Func<ReleaseChannelList>? _releaseChannels;
    private readonly Func<string, string?> _connections;
    private readonly SecretScrubber _scrubber = new();
    private readonly AlertService? _group;
    private readonly AlertService _own;
    private readonly object _gate = new();
    private string? _stamp;
    private DeliveryChannels? _channels;

    public ServerAlerter(string directory, StateDatabase state, string service, string instance, IReadOnlyList<string> kinds, LinkBook links, ISecretResolver resolver,
        Func<string, string?> connections, IAlertSource? runs = null, Func<bool>? leads = null, INotificationFeed? feed = null, Action<string, int>? outbound = null, Func<ReleaseChannelList>? releaseChannels = null,
        TimeProvider? time = null, ILogger? log = null)
    {
        _directory = directory;
        _state = state;
        _resolver = resolver;
        _time = time ?? TimeProvider.System;
        _log = log;
        _leads = leads ?? (() => true);
        _outbound = outbound;
        _releaseChannels = releaseChannels;
        _connections = connections;
        var rules = new Rules(this, kinds);
        var store = new AlertStore(state);
        Delivery = new DeliveryService(new DeliveryStore(state), new PayloadStore(state), new Channels(this), DeliveryPolicy.Default, _scrubber, _time, onlySource: AlertService.ServerMessageSource);
        var scope = $"{AlertService.ServerScope}{service}:";
        _own = new AlertService(rules, store, Delivery, [new LinkAlertSource(links, _time)], feed, _time, scope: scope + instance + ":");
        if (runs is not null) _group = new AlertService(rules, store, Delivery, [runs], feed, _time, scope: scope + "group:");
    }

    /// <summary>The sender of the server's alert messages.</summary>
    public DeliveryService Delivery { get; }

    /// <summary>One pass over the sources; the outbox is sent by <see cref="RunAsync"/> or <see cref="DeliveryService.RunOnceAsync"/>.</summary>
    public async Task<IReadOnlyList<AlertRunResult>> RaiseAsync(CancellationToken cancellationToken = default)
    {
        var results = new List<AlertRunResult> { await _own.RunOnceAsync(cancellationToken).ConfigureAwait(false) };
        if (_group is not null && _leads()) results.Add(await _group.RunOnceAsync(cancellationToken).ConfigureAwait(false));
        return results;
    }

    /// <summary>Raises every minute and sends what waits, until cancelled.</summary>
    [DbDataKit.Failures.FailureEdge("each pass of a server's alerts")]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var sending = Delivery.RunAsync(cancellationToken);
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), _time);
        try
        {
            do
            {
                try
                {
                    foreach (var problem in (await RaiseAsync(cancellationToken).ConfigureAwait(false)).SelectMany(r => r.Problems)) _log?.LogWarning("Alerts: {Problem}", problem);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (_log is not null) DbDataKit.Failures.FailureLog.Fail(_log, ex, "a pass of the server's alerts", level: LogLevel.Warning);
                }
            }
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        await sending.ConfigureAwait(false);
    }

    private string PathOf(string relative) => Path.Combine(_directory, relative.Replace('/', Path.DirectorySeparatorChar));

    // the channels as the folder is now, made again when a file of it changed
    private DeliveryChannels Current()
    {
        lock (_gate)
        {
            var folder = new DirectoryInfo(PathOf(ServerAlertFolder.Folder.TrimEnd('/')));
            var stamp = folder.Exists ? string.Join("|", folder.EnumerateFiles("*", SearchOption.AllDirectories).OrderBy(f => f.FullName, StringComparer.Ordinal).Select(f => $"{f.FullName}:{f.LastWriteTimeUtc.Ticks}:{f.Length}")) : "";
            if (_channels is not null && stamp == _stamp) return _channels;
            _stamp = stamp;
            BindingSet? bindings = null;
            var path = PathOf(ServerAlertFolder.BindingsFile);
            if (File.Exists(path))
            {
                var read = BindingsLoader.Load(File.ReadAllText(path), ServerAlertFolder.BindingsFile, _releaseChannels?.Invoke());
                if (read.Ok) bindings = read.Bindings;
                else _log?.LogWarning("Alerts: {Path} does not read: {Problem}", path, string.Join(" ", read.Diagnostics.Select(d => d.Message)));
            }

            var settings = DeliverySettings.Read(null, path, bindings);
            _channels = new DeliveryChannels(settings, new HeldConnections(this), DeliveryKinds.Default(), _resolver, _scrubber, _time, new Confirmed(bindings))
            {
                Outbound = _outbound,
                ReleaseChannels = _releaseChannels ?? (() => ReleaseChannelList.Default),
            };
            return _channels;
        }
    }

    private sealed class Rules(ServerAlerter owner, IReadOnlyList<string> kinds) : IAlertRules
    {
        IReadOnlyList<AlertRule> IAlertRules.Rules()
        {
            var path = owner.PathOf(ServerAlertFolder.AlertsFile);
            var read = AlertRulesFile.Load(File.Exists(path) ? File.ReadAllText(path) : null, path);
            return read is { Ok: true, Rules: { } rules } ? [.. rules.Where(r => kinds.Contains(r.Kind))] : throw new InvalidOperationException($"The alert rules cannot be read: {read.Problem}");
        }
    }

    private sealed class Channels(ServerAlerter owner) : IDeliveryChannels
    {
        public IReadOnlyList<string> Names => owner.Current().Names;

        public IDeliveryChannel? Find(string name) => owner.Current().Find(name);

        public ChannelResolution Resolve(string name, string? releaseChannel) => owner.Current().Resolve(name, releaseChannel);
    }

    private sealed class Confirmed(BindingSet? bindings) : IProductionBindingChoices
    {
        bool IProductionBindingChoices.Confirmed(string channel, string entry) => bindings?.Find(SlotKind.Delivery, channel)?.ConfirmationOf(entry) is not null;
    }

    private sealed class HeldConnections(ServerAlerter owner) : IDeliveryConnections
    {
        public ConnectionLookup Find(string name)
        {
            if (!BindingsLoader.ConnectionNameOk(name) || owner._connections(name) is not { } text)
                return new ConnectionLookup(null, "", $"This server holds no connection named '{name}' yet: the console hands it over when it next reaches the server.");
            var version = ConnectionCopyVersion.Of(text);
            var load = ConnectionDefinitionLoader.LoadConnectionOfAnyKind(text, $"the connection '{name}'");
            if (load is not { Ok: true, Definition: { } definition })
                return new ConnectionLookup(null, version, $"it has errors ({load.Diagnostics.FirstOrDefault(d => d.Severity == ConfigSeverity.Error)?.Message ?? "it does not read"})");
            return ServerAlertFolder.Refusal(definition) is { } refused ? new ConnectionLookup(null, version, refused) : new ConnectionLookup(definition, version);
        }
    }
}
