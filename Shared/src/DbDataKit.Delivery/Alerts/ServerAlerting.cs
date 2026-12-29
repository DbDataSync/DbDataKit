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

/// <summary>
/// The alert settings a Runner or a Gateway keeps in the folder <c>alerting/</c> of its configuration folder, so it sends its own alerts while the console is down: <c>alerting/alerts.yml</c>
/// (<c>alerts/1</c>, the rules of the kinds it raises), <c>alerting/bindings.yml</c> (<c>bindings/1</c>, the delivery channels those rules name) and <c>alerting/connections/&lt;name&gt;.yml</c>
/// (the connections those channels use, with secret references and never a value). The console writes the folder from its own rules, bindings and connections
/// (<see cref="Copy"/>).
/// Design: docs/alerts.md#what-a-runner-and-a-gateway-keep
/// </summary>
public static class ServerAlertFolder
{
    public const string Folder = "alerting/";
    public const string AlertsFile = Folder + AlertRulesFile.FileName;
    public const string BindingsFile = Folder + BindingsLoader.FileName;
    public const string ConnectionsFolder = Folder + "connections/";

    /// <summary>The kinds of alert a Runner raises: its own failed runs and its links to the console.</summary>
    public static IReadOnlyList<string> RunnerKinds { get; } = [AlertKinds.FailedRun, AlertKinds.StaleLink];

    /// <summary>The kinds of alert a Gateway raises: its links to the console.</summary>
    public static IReadOnlyList<string> GatewayKinds { get; } = [AlertKinds.StaleLink];

    /// <summary>Why <paramref name="text"/>, the file <paramref name="path"/> of the folder, does not read, naming the file; null when it reads or is not a file of the folder.</summary>
    public static string? Check(string path, string text, ReleaseChannelList? channels = null)
    {
        if (path == AlertsFile) return AlertRulesFile.Load(text, path).Problem;
        if (path == BindingsFile)
        {
            var read = BindingsLoader.Load(text, path, channels);
            return read.Ok ? null : Words(path, read.Diagnostics);
        }

        if (!path.StartsWith(ConnectionsFolder, StringComparison.Ordinal)) return null;
        var load = ConnectionDefinitionLoader.LoadConnectionOfAnyKind(text, path);
        return load.Ok ? null : Words(path, load.Diagnostics);
    }

    private static string Words(string path, IReadOnlyList<ConfigDiagnostic> diagnostics) =>
        $"{path}: {string.Join(" ", diagnostics.Where(d => d.Severity == ConfigSeverity.Error).Select(d => d.Line > 0 ? $"line {d.Line}: {d.Message}" : d.Message))}";

    /// <summary>
    /// The files of a server's <c>alerting/</c> folder, by path, for the rules of <paramref name="kinds"/> that are on: the rules, the delivery channels they name and the connections of those
    /// channels (as <paramref name="connectionText"/> gives each, null for one that is not there). Empty when no rule of those kinds is on, so a server that has nothing to send keeps no folder.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Copy(IReadOnlyList<AlertRule> rules, BindingSet bindings, Func<string, string?> connectionText, IReadOnlyList<string> kinds)
    {
        var on = rules.Where(r => r.Written && r.Enabled && kinds.Contains(r.Kind)).ToList();
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (on.Count == 0) return files;
        files[AlertsFile] = AlertRulesFile.Write(on);
        var slots = on.Select(r => r.Channel).OfType<string>().Distinct(StringComparer.Ordinal)
            .Select(c => bindings.OfKind(SlotKind.Delivery).FirstOrDefault(s => string.Equals(s.Name, c, StringComparison.OrdinalIgnoreCase))).OfType<SlotBinding>().ToList();
        if (slots.Count == 0) return files;
        files[BindingsFile] = BindingsWriter.Write(new BindingSet(slots));
        foreach (var name in slots.SelectMany(s => s.PerChannel.Values).SelectMany(v => v).Select(e => e.Connection).Distinct(StringComparer.Ordinal))
            if (connectionText(name) is { } text) files[ConnectionsFolder + name + ".yml"] = text;
        return files;
    }
}

/// <summary>
/// A Runner's or a Gateway's own alerts, from its own state, through its own outbox and the delivery channels of its <see cref="ServerAlertFolder"/>: each instance raises its own stale links to the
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
    private readonly SecretScrubber _scrubber = new();
    private readonly AlertService? _group;
    private readonly AlertService _own;
    private readonly object _gate = new();
    private string? _stamp;
    private DeliveryChannels? _channels;

    public ServerAlerter(string directory, StateDatabase state, string service, string instance, IReadOnlyList<string> kinds, LinkBook links, ISecretResolver resolver,
        IAlertSource? runs = null, Func<bool>? leads = null, INotificationFeed? feed = null, Action<string, int>? outbound = null, Func<ReleaseChannelList>? releaseChannels = null,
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
            _channels = new DeliveryChannels(settings, new FolderConnections(this), DeliveryKinds.Default(), _resolver, _scrubber, _time, new Confirmed(bindings))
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

    private sealed class FolderConnections(ServerAlerter owner) : IDeliveryConnections
    {
        public ConnectionLookup Find(string name)
        {
            if (!BindingsLoader.ConnectionNameOk(name)) return ConnectionLookup.Missing(name);
            var relative = ServerAlertFolder.ConnectionsFolder + name + ".yml";
            var file = new FileInfo(owner.PathOf(relative));
            if (!file.Exists) return ConnectionLookup.Missing(name);
            var version = $"{file.LastWriteTimeUtc.Ticks}:{file.Length}";
            var load = ConnectionDefinitionLoader.LoadConnectionOfAnyKind(File.ReadAllText(file.FullName), relative);
            return load is { Ok: true, Definition: { } definition }
                ? new ConnectionLookup(definition, version)
                : new ConnectionLookup(null, version, $"its file has errors ({load.Diagnostics.FirstOrDefault(d => d.Severity == ConfigSeverity.Error)?.Message ?? "it does not read"})");
        }
    }
}
