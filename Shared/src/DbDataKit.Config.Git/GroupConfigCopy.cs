using System.Text.Json;
using System.Text.Json.Nodes;

namespace DbDataKit.Config.Git;

/// <summary>Where one instance of a group stands with the group's configuration folder: the commit and digest it holds, when it last looked, and why it did not take the folder.</summary>
public sealed record GroupInstanceCopy(string Name, string? Commit, string? Digest, DateTimeOffset CheckedAt, string? Problem);

/// <summary>
/// Hands the configuration folder the console sent to one instance of a group to every other instance. The console calls a group at one address, so only one instance
/// receives the folder; that instance keeps it in the group's shared state (<see cref="Share"/>), and every instance follows it (<see cref="Follow"/>,
/// every <see cref="Interval"/>), putting it in its own copy as the console would. Each instance records where it stands in the group's state too, so
/// the instance the console reads reports every instance (<see cref="Instances"/>), and the console shows one that is behind.
/// <para>
/// An instance with changes of its own that the console has not taken (a file edited by hand on its machine) keeps them and does not take the folder: it
/// reports why instead. The state is reached through <paramref name="get"/> and <paramref name="put"/>, a group setting's read and its compare-and-set
/// write (<c>put(name, value, expected)</c> returns the value now stored; <c>expected</c> null writes only a name not yet there).
/// </para>
/// Design: DbDataKit/README.md#the-servers-configuration
/// </summary>
public sealed class GroupConfigCopy(LocalConfigCopy copy, Func<string, string?> get, Func<string, string, string?, string> put, string instanceName,
    Func<IReadOnlyDictionary<string, string>, string?>? check = null, Func<string, string, string>? adjust = null, Action? applied = null, TimeProvider? clock = null)
{
    /// <summary>The group setting that holds the configuration folder the console last sent to any instance.</summary>
    public const string FolderSetting = "config-copy:folder";

    /// <summary>The group setting that holds where each instance stands.</summary>
    public const string InstancesSetting = "config-copy:instances";

    /// <summary>How often each instance looks for a newer configuration folder.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    /// <summary>How often an instance whose standing did not change writes it again, so the group's state is not written on every look.</summary>
    public static readonly TimeSpan Refresh = TimeSpan.FromMinutes(1);

    /// <summary>How long an instance that stopped reporting is still listed.</summary>
    public static readonly TimeSpan Forgotten = TimeSpan.FromDays(1);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>The copy of this instance.</summary>
    public LocalConfigCopy Copy => copy;

    /// <summary>The text this instance writes for a file of a configuration folder it puts in place, when that differs on each machine of the group (null: the text as sent).</summary>
    public Func<string, string, string>? Adjust => adjust;

    /// <summary>
    /// Keeps the configuration folder the console just put in place here, received as <paramref name="files"/>, for the other instances, and reports this instance. With
    /// <paramref name="force"/> (a person chose the console's version), an instance with files changed on its own machine takes the folder over them.
    /// </summary>
    public void Share(ConfigCopyHeld held, IReadOnlyDictionary<string, string> files, bool force = false)
    {
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(files);
        var value = new JsonObject
        {
            ["commit"] = held.Commit, ["digest"] = held.Digest, ["from"] = held.From, ["received_at"] = held.ReceivedAt, ["force"] = force,
            ["files"] = new JsonObject(files.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => KeyValuePair.Create(f.Key, (JsonNode?)f.Value))),
        }.ToJsonString();
        Replace(FolderSetting, _ => value);
        Report(null);
    }

    /// <summary>
    /// Puts the group's configuration folder in place here when this instance holds another version, and reports where it stands. Returns why it does not hold the folder, or null.
    /// <para>
    /// An instance that never held a configuration folder takes the group's over the files it started with: it joined the group, and the group's configuration is the
    /// one the console keeps. An instance with files changed on its own machine since the last folder it took is in conflict with the group: it keeps its files,
    /// takes nothing, and reports the files and both commits, until a person keeps the console's version (a folder shared with <c>force</c>) or undoes the
    /// change. The reason the console holds the server back (<see cref="ConfigCopyStatus.Problem"/>) is reported too.
    /// </para>
    /// </summary>
    public string? Follow()
    {
        if (get(FolderSetting) is not { } text) return Report(ProblemHere());
        JsonObject folder;
        try { folder = JsonNode.Parse(text) as JsonObject ?? throw new JsonException("not an object"); }
        catch (JsonException ex) { return Report($"The group's configuration folder in its state does not read ({ex.Message})."); }
        var (commit, digest) = ((string?)folder["commit"] ?? "", (string?)folder["digest"] ?? "");
        ConfigCopyStatus status;
        try { status = copy.Status(); }
        catch (ConfigCopyException ex) { return Report(ex.Message); }
        if (status.Held?.Digest == digest) return Report(status.Problem);
        var forced = folder["force"] is JsonValue f && f.TryGetValue<bool>(out var force) && force;
        if (status.Held is { } held && (status.Changes.Count > 0 || status.Unrecorded.Count > 0) && !forced)
            return Report($"{instanceName} is in conflict with its group: {string.Join(", ", status.Changed.Keys)} changed on its machine since commit {Short(held.Commit)}, " +
                $"and the group holds commit {Short(commit)}. It keeps its files and takes nothing until the change is undone there, made in the console's configuration, " +
                "or the console's version is kept on the Configuration screen.");
        var files = (folder["files"] as JsonObject ?? []).ToDictionary(f => f.Key, f => (string?)f.Value ?? "", StringComparer.Ordinal);
        try
        {
            copy.Apply(commit, digest, status.LocalDigest, files, (string?)folder["from"], check, adjust);
            applied?.Invoke();
            return Report(null);
        }
        catch (ConfigCopyException ex) { return Report(ex.Message); }
    }

    /// <summary>The digest of the configuration folder the group's state holds for the instances to follow; null while it holds none.</summary>
    public string? SharedDigest()
    {
        if (get(FolderSetting) is not { } text) return null;
        try { return (string?)(JsonNode.Parse(text) as JsonObject)?["digest"]; }
        catch (JsonException) { return null; }
    }

    /// <summary>Every instance of the group that reported in the last <see cref="Forgotten"/>, by name.</summary>
    public IReadOnlyList<GroupInstanceCopy> Instances() =>
        [.. Read(get(InstancesSetting)).Values.Where(i => i.CheckedAt > _clock.GetUtcNow() - Forgotten).OrderBy(i => i.Name, StringComparer.Ordinal)];

    /// <summary>The instances as an answer lists them.</summary>
    public static JsonArray InstancesJson(IEnumerable<GroupInstanceCopy> instances) => new([.. instances.Select(i => (JsonNode)new JsonObject
    {
        ["name"] = i.Name, ["commit"] = i.Commit, ["digest"] = i.Digest, ["checked_at"] = i.CheckedAt, ["problem"] = i.Problem,
    })]);

    private string? ProblemHere()
    {
        try { return copy.Status().Problem; }
        catch (ConfigCopyException ex) { return ex.Message; }
    }

    private string? Report(string? problem)
    {
        ConfigCopyHeld? held = null;
        try { held = copy.Status().Held; }
        catch (ConfigCopyException ex) { problem ??= ex.Message; }
        var now = _clock.GetUtcNow();
        var me = new GroupInstanceCopy(instanceName, held?.Commit, held?.Digest, now, problem);
        if (Read(get(InstancesSetting)).GetValueOrDefault(instanceName) is { } last && last.CheckedAt > now - Refresh
            && last with { CheckedAt = now } == me) return problem;
        Replace(InstancesSetting, current =>
        {
            var all = Read(current);
            all[instanceName] = me;
            return new JsonObject(all.Values.Where(i => i.CheckedAt > now - Forgotten).OrderBy(i => i.Name, StringComparer.Ordinal)
                .Select(i => KeyValuePair.Create(i.Name, (JsonNode?)new JsonObject
                {
                    ["commit"] = i.Commit, ["digest"] = i.Digest, ["checked_at"] = i.CheckedAt, ["problem"] = i.Problem,
                }))).ToJsonString();
        });
        return problem;
    }

    // writes the setting from what it holds now, again when another instance wrote it in between
    private void Replace(string name, Func<string?, string> next)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var current = get(name);
            var value = next(current);
            if (put(name, value, current) == value) return;
        }
        throw new InvalidOperationException($"The group setting '{name}' changed on every one of ten tries to write it.");
    }

    private static Dictionary<string, GroupInstanceCopy> Read(string? text)
    {
        var all = new Dictionary<string, GroupInstanceCopy>(StringComparer.Ordinal);
        if (text is null) return all;
        // only this class writes the setting; one that does not read fails the call, and the caller's log says why
        foreach (var (name, node) in JsonNode.Parse(text) as JsonObject ?? [])
            if (node is JsonObject o && o["checked_at"]?.GetValue<DateTimeOffset>() is { } at)
                all[name] = new GroupInstanceCopy(name, (string?)o["commit"], (string?)o["digest"], at, (string?)o["problem"]);
        return all;
    }

    private static string Short(string commit) => commit.Length > 7 ? commit[..7] : commit;
}
