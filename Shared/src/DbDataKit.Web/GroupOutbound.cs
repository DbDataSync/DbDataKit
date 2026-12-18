using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Config.Git;
using DbDataKit.Outbound;
using Microsoft.Extensions.Hosting;

namespace DbDataKit.Web.Trust;

/// <summary>
/// A group's outbound list, so every instance of the group checks the same list: kept in the group's settings file of its copy of the console's configuration
/// (<see cref="GroupConfigFile"/>, the line <c>outbound:</c>), or in the group's settings in its state (the <c>setting</c> table of the <c>trust</c> module) for a
/// service that keeps no copy yet. Only an administrator changes it, on the service's settings screen, with its <c>outbound set</c> command or in the console's
/// repository. No list: the group connects anywhere. The destinations a service adds for its own work (the console it joined, its telemetry endpoint) are never
/// stored here: each instance adds its own to its gate.
/// </summary>
public sealed class GroupOutboundList
{
    private readonly IGroupSettings? settings;
    private readonly GroupConfigFile? file;

    /// <summary>The list in the group's settings in its state.</summary>
    public GroupOutboundList(IGroupSettings settings) => this.settings = settings ?? throw new ArgumentNullException(nameof(settings));

    /// <summary>The list in the group's settings file of its copy of the console's configuration, the line <c>outbound:</c>.</summary>
    public GroupOutboundList(GroupConfigFile file) => this.file = file ?? throw new ArgumentNullException(nameof(file));

    /// <summary>The name of the group setting.</summary>
    public const string Setting = "outbound-list";

    /// <summary>What a refusal of an entry names as its source.</summary>
    public const string Source = "the group's outbound list";

    /// <summary>The stored text, or null when the group has no list (it connects anywhere).</summary>
    public string? Text() => file is null
        ? settings!.Get(Setting)
        : file.List(OutboundSettings.Key) is { } entries ? new JsonObject { ["entries"] = new JsonArray([.. entries.Select(e => (JsonNode?)JsonValue.Create(e))]) }.ToJsonString() : null;

    /// <summary>The list as stored; <see cref="OutboundList.Unrestricted"/> when the group has none. A stored value that does not read fails with <see cref="OutboundSettingsException"/>.</summary>
    public OutboundList Load() => Read(Text());

    /// <summary>Reads a stored text (<c>{"entries": [...]}</c>, or <c>{"entries": null}</c> for every destination).</summary>
    public static OutboundList Read(string? text)
    {
        if (text is null) return OutboundList.Unrestricted;
        JsonNode? entries;
        try { entries = (JsonNode.Parse(text) as JsonObject)?["entries"]; }
        catch (JsonException ex) { throw new OutboundSettingsException($"{Source} in the group's state cannot be read ({ex.Message}); set it again with the service's `outbound set` command.", ex); }
        if (entries is null) return OutboundList.Unrestricted;
        if (entries is not JsonArray array) throw new OutboundSettingsException($"{Source} in the group's state is not a list; set it again with the service's `outbound set` command.");
        return OutboundList.Parse([.. array.Select(e => e?.GetValue<string>() ?? "")], Source);
    }

    /// <summary>
    /// Checks the entries and stores them as the group's list: null for every destination, an empty list for none. A wrong entry fails with <see cref="OutboundSettingsException"/> naming it, and nothing is stored.
    /// A list kept in a settings file records the change in <paramref name="author"/>'s name, which it then needs.
    /// </summary>
    public OutboundList Save(IReadOnlyList<string>? entries, GitAuthor? author = null)
    {
        var list = entries is null ? OutboundList.Unrestricted : OutboundList.Parse(entries, Source);
        if (file is not null)
        {
            file.SetList(OutboundSettings.Key, entries, entries is null ? "Remove the outbound list" : $"Set the outbound list ({entries.Count} entr{(entries.Count == 1 ? "y" : "ies")})",
                author ?? throw new ArgumentNullException(nameof(author), "A list kept in a settings file is changed in a person's name."));
            return list;
        }
        var value = new JsonObject { ["entries"] = entries is null ? null : new JsonArray([.. entries.Select(e => (JsonNode?)JsonValue.Create(e.Trim()))]) }.ToJsonString();
        // another instance may write at the same moment: the last write is the group's list
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var was = settings!.Get(Setting);
            if (settings.Put(Setting, value, was) == value) break;
        }

        return list;
    }
}

/// <summary>A connection of a service that its outbound list leaves out, or whose secret names another address than the one stored with it.</summary>
/// <param name="Connection">The connection's name.</param>
/// <param name="Destination">The address the connection goes to (<c>host:port</c>), when it is known.</param>
/// <param name="Problem">What is wrong, in a sentence.</param>
public sealed record OutboundConnectionProblem(string Connection, string? Destination, string Problem);

/// <summary>
/// Applies the group's list on this instance when another instance or the command line changed it: every <see cref="Interval"/> it reads the stored text and, when it differs from what the gate uses, replaces
/// the gate's list and calls <c>changed</c> (which checks the service's connections again). It does not touch the state when the host starts: the first read is one interval later.
/// </summary>
public sealed class GroupOutboundRefresh(GroupOutboundList store, OutboundGate gate, TimeSpan interval, Action? changed = null, Microsoft.Extensions.Logging.ILogger? log = null) : BackgroundService
{
    private string? seen;
    private bool first = true;

    public TimeSpan Interval { get; } = interval;

    /// <summary>Tells the refresh what the gate uses now (the start read it, or this instance saved it), so the next read does not apply it again.</summary>
    public void Saw(string? text)
    {
        seen = text;
        first = false;
    }

    /// <summary>Reads the stored list once and applies it when it changed; true when it did.</summary>
    public bool RefreshOnce()
    {
        var text = store.Text();
        if (!first && text == seen) return false;
        var list = GroupOutboundList.Read(text);
        gate.Replace(list);
        Saw(text);
        changed?.Invoke();
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try { RefreshOnce(); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // a state that does not answer, or a stored list that does not read: the gate keeps the list it has
                    Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(log ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, ex, "The group's outbound list could not be read again; the list read before stays in use.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { /* the host stops */ }
    }
}

/// <summary>What <see cref="OutboundCommand"/> needs from its service.</summary>
/// <param name="Program">The program's name, for the usage lines (<c>dbdatakit-runner</c>).</param>
/// <param name="Options">The options every verb takes besides its own (<c>repo</c>, <c>group</c>).</param>
/// <param name="Where">The usage of those options (<c>[--repo &lt;server directory&gt;] [--group &lt;name&gt;]</c>).</param>
/// <param name="Open">Opens the group's list for the arguments given.</param>
/// <param name="Audit">Records a change: the outcome and the detail, as a person at this machine.</param>
/// <param name="Connections">The connections a list would leave out, for the confirmation of <c>set</c>; null when the service has none to check.</param>
public sealed record OutboundCommandOptions(
    string Program, IReadOnlyCollection<string> Options, string Where, Func<CliArgs, GroupOutboundList> Open, Action<CliArgs, string, object> Audit,
    Func<CliArgs, OutboundList, IReadOnlyList<OutboundConnectionProblem>>? Connections = null);

/// <summary>
/// <c>outbound show|set|clear</c>: the group's outbound list for a scripted install, the same list the settings screen edits. <c>set &lt;entry&gt;...</c> stores the entries (<c>set --none</c> stores an
/// empty list: only the destinations the service adds itself); <c>clear</c> removes the list, so the group connects anywhere. A <c>set</c> that would cut off a connection the service has names them and
/// changes nothing unless <c>--yes</c> is given. A running server applies a change within its refresh interval.
/// </summary>
public static class OutboundCommand
{
    public const string SetVerb = "outbound.set";

    public static Noun Create(OutboundCommandOptions o) => new("outbound", "The group's outbound list: the destinations the service's own process may connect to",
    [
        new Verb("show", "The group's outbound list", EffectClass.OfflineOnly, o.Where, (args, context) => ShowAsync(args, context, o),
            DataSchemas.Object([("restricted", DataSchemas.Boolean), ("entries", DataSchemas.StringList)], "restricted", "entries")),
        new Verb("set", "Store the group's outbound list: the entries given, or none with --none; --yes accepts that it cuts off a connection", EffectClass.TargetDataWrites,
            $"<entry>... | --none [--yes] {o.Where}", (args, context) => SetAsync(args, context, o, clear: false),
            DataSchemas.Object([("restricted", DataSchemas.Boolean), ("entries", DataSchemas.StringList)], "restricted", "entries")),
        new Verb("clear", "Remove the group's outbound list: the service connects anywhere", EffectClass.TargetDataWrites, o.Where, (args, context) => SetAsync(args, context, o, clear: true),
            DataSchemas.Object([("restricted", DataSchemas.Boolean), ("entries", DataSchemas.StringList)], "restricted", "entries")),
    ]);

    private static async Task<int> ShowAsync(string[] args, CliContext context, OutboundCommandOptions o)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string>(o.Options));
        if (parsed.Unknown.Count > 0 || parsed.Words.Count > 0)
        {
            await context.Error.WriteLineAsync($"Usage: {o.Program} outbound show {o.Where}");
            return CliExit.Usage;
        }

        OutboundList list;
        try { list = o.Open(parsed).Load(); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OutboundSettingsException)
        {
            await context.Error.WriteLineAsync(ex.Message);
            return CliExit.Failure;
        }

        Report(context, list);
        await context.Out.WriteLineAsync(!list.Restricted ? "The group has no outbound list: the service connects anywhere."
            : list.Entries.Count == 0 ? "The group's outbound list is empty: the service connects only to the destinations it adds itself."
            : "The group's outbound list:\n" + string.Concat(list.Entries.Select(e => $"  {e}\n")).TrimEnd('\n'));
        return CliExit.Ok;
    }

    private static async Task<int> SetAsync(string[] args, CliContext context, OutboundCommandOptions o, bool clear)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string> { "none", "yes" }, new HashSet<string>(o.Options));
        var usage = clear ? $"{o.Program} outbound clear {o.Where}" : $"{o.Program} outbound set <entry>... | --none [--yes] {o.Where}";
        if (parsed.Unknown.Count > 0 || (clear ? parsed.Words.Count > 0 || parsed.Has("none") : parsed.Has("none") == parsed.Words.Count > 0))
        {
            await context.Error.WriteLineAsync($"Usage: {usage}");
            return CliExit.Usage;
        }

        IReadOnlyList<string>? entries = clear ? null : parsed.Has("none") ? [] : parsed.Words;
        try
        {
            var candidate = entries is null ? OutboundList.Unrestricted : OutboundList.Parse(entries, GroupOutboundList.Source);
            var cut = o.Connections?.Invoke(parsed, candidate) ?? [];
            if (cut.Count > 0 && !parsed.Has("yes"))
            {
                await context.Error.WriteLineAsync("This list would cut off connections the service has; nothing was changed. Add their addresses, or run the command again with --yes:\n" +
                    string.Concat(cut.Select(c => $"  {c.Connection}{(c.Destination is null ? "" : $" ({c.Destination})")}: {c.Problem}\n")).TrimEnd('\n'));
                o.Audit(parsed, "refused", new { reason = "the list would cut off connections", cut_off = cut.Select(c => c.Connection).ToArray() });
                return CliExit.Failure;
            }

            var (name, email) = ManagementIdentity.LocalAuthor(Environment.UserName);
            var list = o.Open(parsed).Save(entries, new GitAuthor(name, email));
            o.Audit(parsed, "ok", new { restricted = list.Restricted, entries = entries?.Count, cut_off = cut.Select(c => c.Connection).ToArray() });
            Report(context, list);
            await context.Out.WriteLineAsync((!list.Restricted ? "The group's outbound list is removed: the service connects anywhere."
                : $"The group's outbound list has {list.Entries.Count} destination{(list.Entries.Count == 1 ? "" : "s")}.") + " A running server applies it within a few seconds.");
            return CliExit.Ok;
        }
        catch (OutboundSettingsException ex)
        {
            await context.Error.WriteLineAsync(ex.Message);
            return CliExit.Usage;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            await context.Error.WriteLineAsync(ex.Message);
            return CliExit.Failure;
        }
    }

    private static void Report(CliContext context, OutboundList list)
    {
        context.Data["restricted"] = list.Restricted;
        context.Data["entries"] = list.Entries.ToArray();
    }
}
