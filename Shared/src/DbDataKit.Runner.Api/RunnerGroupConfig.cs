using System.Globalization;
using DbDataKit.Config.Git;
using DbDataKit.Runner.Execution;
using DbDataKit.Outbound;
using DbDataKit.Web.Trust;

namespace DbDataKit.Runner.Api;

/// <summary>
/// The Runner group's settings that a person chooses, in <c>runner.yaml</c> of the runner's copy of its part of the console's configuration (format
/// <c>runner/2</c>): the channels it serves, its outbound list, whether it requires signed versions and a trial run before production, and the limits
/// of its tasks. The console's
/// repository keeps the file in <c>servers/&lt;instance id&gt;/runner.yaml</c> and sends it to every instance of the group; each instance reads it from its
/// copy, so it applies them while the console is down.
/// <code>
/// schema: runner/2
/// channels: [prod, test, dev]
/// outbound:
///   - https://api.example.com
///   - tcp://db.example.com:5432
/// require_signatures: true
/// require_trial_run: true
/// limits:
///   default: { timeout: 1h, memory_mb: 2048 }
///   ceiling: { timeout: 4h, memory_mb: 4096, cpu: 2 }
///   packages:
///     nightly-load: { memory_mb: 8192 }
/// </code>
/// Design: DbDataRunner/README.md#the-groups-settings
/// </summary>
public static class RunnerGroupConfig
{
    /// <summary>The file's path in the copy.</summary>
    public const string FileName = "runner.yaml";

    /// <summary>The format the file names (<c>schema: runner/1</c>).</summary>
    public const string Format = "runner/2";

    public const string ChannelsKey = "channels";

    /// <summary>The section of the tasks' limits (<see cref="GroupLimits"/>).</summary>
    public const string LimitsKey = "limits";

    /// <summary>The limits a section sets, each one as a manifest's <c>limits</c> names it.</summary>
    public static IReadOnlyList<string> LimitNames { get; } = ["timeout", "memory_mb", "cpu"];

    /// <summary>Every setting of the file.</summary>
    public static IReadOnlyDictionary<string, GroupConfigKind> Keys { get; } = new Dictionary<string, GroupConfigKind>(StringComparer.Ordinal)
    {
        [ChannelsKey] = GroupConfigKind.List,
        [OutboundSettings.Key] = GroupConfigKind.List,
        [RunnerPublishing.RequireSignaturesSetting] = GroupConfigKind.Flag,
        [RunnerPublishing.RequireTrialRunSetting] = GroupConfigKind.Flag,
        [LimitsKey] = GroupConfigKind.Mapping,
    };

    /// <summary>The channels a runner serves when the file names none.</summary>
    public static IReadOnlyList<string> DefaultChannels { get; } = ["prod", "dev"];

    /// <summary>The file in the copy <paramref name="copy"/>.</summary>
    public static GroupConfigFile Open(LocalConfigCopy copy) => new(copy, FileName, Format, Keys, Check);

    /// <summary>The channels the file names, or <see cref="DefaultChannels"/> when it names none.</summary>
    public static IReadOnlyList<string> Channels(GroupConfigFile file) => file.List(ChannelsKey) is { Count: > 0 } channels ? channels : DefaultChannels;

    /// <summary>
    /// Why <paramref name="text"/> is not a <c>runner.yaml</c> a runner can run from, naming the file and the line or the setting; null when it is. Besides the
    /// format, each channel is a name (a letter, then letters, digits, <c>_</c>, <c>.</c> or <c>-</c>), each outbound entry is a destination, and the limits are
    /// <see cref="Limits(IReadOnlyDictionary{string, string}?, string)"/>'s. A file of the format before (<c>runner/1</c>) is refused, naming what changed.
    /// </summary>
    public static string? Check(string text, string source)
    {
        var (values, problem) = GroupConfigFile.Parse(text, source, Format, Keys);
        if (problem is not null && PreviousFormat(text))
            return $"{source} is a file of {PreviousFormatName}, which this release does not read: change its first line to `schema: {Format}`. " +
                $"The format adds the section `{LimitsKey}` (the tasks' default and ceiling of time, memory and CPU), which replaces the Runner's posture setting `longer_limits`.";
        if (problem is not null) return problem;
        try { Limits(values.GetValueOrDefault(LimitsKey) as IReadOnlyDictionary<string, string>, source); }
        catch (GroupConfigException ex) { return ex.Message; }
        if (values.GetValueOrDefault(ChannelsKey) is IReadOnlyList<string> channels && channels.FirstOrDefault(c => !PackageManifestValidator.NameRule.IsMatch(c)) is { } bad)
            return $"{source}: '{bad}' in `{ChannelsKey}` is not a channel name: use 1 to 64 lowercase letters, digits, '-' or '_', starting with a letter or digit.";
        if (values.GetValueOrDefault(OutboundSettings.Key) is IReadOnlyList<string> entries)
        {
            try { OutboundList.Parse(entries, source); }
            catch (OutboundSettingsException ex) { return ex.Message; }
        }
        return null;
    }

    /// <summary>The format before this one, which a file is refused for.</summary>
    public const string PreviousFormatName = "runner/1";

    private static bool PreviousFormat(string text) =>
        text.Split('\n').Select(l => l.Split('#')[0].Trim()).FirstOrDefault(l => l.Length > 0) is { } first && first.Replace(" ", "", StringComparison.Ordinal) == GroupConfigFile.SchemaKey + ":" + PreviousFormatName;

    /// <summary>The group's limits the file sets: <see cref="GroupLimits.None"/> when it sets none. Throws <see cref="GroupConfigException"/> when the file does not read.</summary>
    public static GroupLimits Limits(GroupConfigFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return Limits(file.Mapping(LimitsKey), file.FilePath);
    }

    /// <summary>A function that reads the group's limits from the file each time it is called, for the executor's <see cref="TaskExecutorOptions.GroupLimits"/>.</summary>
    public static Func<GroupLimits> LimitsOf(GroupConfigFile file) => () => Limits(file);

    /// <summary>
    /// The limits of the section's leaves (<c>default.timeout</c>, <c>ceiling.memory_mb</c>, <c>packages.nightly-load.cpu</c>). Each limit is
    /// <see cref="LimitNames"/>' and is above zero: <c>timeout</c> a length of time (<c>90m</c>, <c>4h</c>), <c>memory_mb</c> a whole number of MiB, <c>cpu</c>
    /// a number of cores; a package is named as a package is; a default over its ceiling is refused, so the file never says one thing and runs another.
    /// </summary>
    public static GroupLimits Limits(IReadOnlyDictionary<string, string>? leaves, string source)
    {
        if (leaves is null or { Count: 0 }) return GroupLimits.None;
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var (path, value) in leaves)
        {
            var parts = path.Split('.');
            var (section, name) = parts switch
            {
                ["default" or "ceiling", var limit] => (parts[0], limit),
                ["packages", var package, var limit] when PackageManifestValidator.NameRule.IsMatch(package) => ("packages." + package, limit),
                ["packages", var package, _] => throw new GroupConfigException($"{source}: `{LimitsKey}.{path}` names '{package}', which is not a package name: use 1 to 64 lowercase letters, digits, '-' or '_', starting with a letter or digit."),
                _ => throw new GroupConfigException($"{source}: `{LimitsKey}.{path}` is not a limit. The section holds `default`, `ceiling` and `packages.<package>`, each with {string.Join(", ", LimitNames)}."),
            };
            if (!LimitNames.Contains(name))
                throw new GroupConfigException($"{source}: `{LimitsKey}.{path}` is not a limit. The section holds `default`, `ceiling` and `packages.<package>`, each with {string.Join(", ", LimitNames)}.");
            (sections.TryGetValue(section, out var held) ? held : sections[section] = new(StringComparer.Ordinal))[name] = value;
        }

        LimitValues Of(string section)
        {
            if (!sections.TryGetValue(section, out var values)) return LimitValues.None;
            string Where(string name) => $"{source}: `{LimitsKey}.{section}.{name}`";
            TimeSpan? timeout = values.TryGetValue("timeout", out var t)
                ? PackageManifestReader.ParseDuration(t) is { } span && span > TimeSpan.Zero ? span : throw new GroupConfigException($"{Where("timeout")} is '{t}': a length of time above zero, a number and a unit (30m, 4h, 1d).")
                : null;
            int? memory = values.TryGetValue("memory_mb", out var m)
                ? int.TryParse(m, NumberStyles.None, CultureInfo.InvariantCulture, out var mb) && mb > 0 ? mb : throw new GroupConfigException($"{Where("memory_mb")} is '{m}': a whole number of MiB above zero (4096).")
                : null;
            decimal? cpu = values.TryGetValue("cpu", out var c)
                ? decimal.TryParse(c, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var cores) && cores > 0 ? cores : throw new GroupConfigException($"{Where("cpu")} is '{c}': a number of cores above zero, written with a point (1.5).")
                : null;
            return new LimitValues(timeout, memory, cpu);
        }

        var byDefault = Of("default");
        var ceiling = Of("ceiling");
        void NotOver<T>(string name, T? value, T? most) where T : struct, IComparable<T>
        {
            if (value is { } v && most is { } top && v.CompareTo(top) > 0)
                throw new GroupConfigException($"{source}: `{LimitsKey}.default.{name}` ({leaves["default." + name]}) is over `{LimitsKey}.ceiling.{name}` ({leaves["ceiling." + name]}): a task that asks for nothing would get more than one that asks. Lower the default or raise the ceiling.");
        }
        NotOver("timeout", byDefault.Timeout, ceiling.Timeout);
        NotOver("memory_mb", byDefault.MemoryMb, ceiling.MemoryMb);
        NotOver("cpu", byDefault.Cpu, ceiling.Cpu);
        var packages = sections.Keys.Where(k => k.StartsWith("packages.", StringComparison.Ordinal))
            .ToDictionary(k => k["packages.".Length..], Of, StringComparer.Ordinal);
        return new GroupLimits(byDefault, ceiling, packages);
    }

    /// <summary>The leaves of the section that holds <paramref name="limits"/>, as <see cref="GroupConfigFile.SetMapping"/> writes them.</summary>
    public static IReadOnlyDictionary<string, string> LeavesOf(GroupLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        var leaves = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string section, LimitValues values)
        {
            if (values.Timeout is { } t) leaves[section + ".timeout"] = PackageManifestWriter.Duration(t);
            if (values.MemoryMb is { } m) leaves[section + ".memory_mb"] = m.ToString(CultureInfo.InvariantCulture);
            if (values.Cpu is { } c) leaves[section + ".cpu"] = c.ToString(CultureInfo.InvariantCulture);
        }
        Add("default", limits.Default);
        Add("ceiling", limits.Ceiling);
        foreach (var (package, values) in limits.Packages.OrderBy(p => p.Key, StringComparer.Ordinal)) Add("packages." + package, values);
        return leaves;
    }

    /// <summary>The names an earlier release kept these settings under in the group's state, which this release does not read.</summary>
    public static IReadOnlyList<string> SettingsInState { get; } = [GroupOutboundList.Setting, RunnerPublishing.RequireSignaturesSetting, RunnerPublishing.RequireTrialRunSetting, "require_sandbox_run"];

    /// <summary>
    /// Takes out of the group's state each of these settings an earlier release kept there, and says, for each, its value and that it is now set in
    /// <c>runner.yaml</c>: the value is not carried over, so a person sets it again where it is kept now. Returns the lines said.
    /// </summary>
    public static IReadOnlyList<string> DropSettingsInState(GroupSettings settings, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var said = new List<string>();
        foreach (var name in SettingsInState)
        {
            if (settings.Get(name) is not { } value || !settings.Remove(name)) continue;
            var line = $"The group's state held the setting '{name}' ({value}), which this release no longer reads: the group's settings are in {FileName} of the runner's copy of the console's configuration. " +
                "The setting was removed from the state; set it again on the runner's settings in the console, or in the console's configuration repository.";
            log(line);
            said.Add(line);
        }
        return said;
    }

    /// <summary>The name and address a change made by <paramref name="actor"/> is recorded under in the copy, for the console's repository.</summary>
    public static GitAuthor AuthorOf(RunnerActor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var (name, email) = actor.ViaKind == "command" ? ManagementIdentity.LocalAuthor(actor.Display) : ManagementIdentity.ActorAuthor(actor.Id, actor.Display, actor.ViaId);
        return new GitAuthor(name, email);
    }
}
