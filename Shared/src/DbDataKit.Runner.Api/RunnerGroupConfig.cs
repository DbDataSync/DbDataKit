using System.Globalization;
using DbDataKit.Config.Git;
using DbDataKit.Runner.Execution;
using DbDataKit.Outbound;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataKit.Runner.Api;

/// <summary>
/// The Runner group's settings that a person chooses, in <c>runner.yaml</c> of the runner's copy of its configuration folder in the console's configuration repository (format
/// <c>runner/2</c>): the channels it serves, its outbound list, whether it requires signed versions and a trial run before production, the limits
/// of its tasks, the labels an administrator gives the runners of each machine, and the group's <c>logs:</c> section (<see cref="LogsSection"/>). The console's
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
/// labels:                                   # machine name -> the labels of every runner on it
///   build-01: [gpu, site:oslo]
/// gateways:                                 # the Gateway groups its tasks' data changes are told to
///   - gateway/edge https://gateway.example.com:7810
/// logs:                                     # the level and the days of every runner's log, set on the console's Logs page
///   level: warning
///   keep_days: 30
/// </code>
/// Design: DbDataRunner/README.md#the-groups-settings
/// </summary>
public static class RunnerGroupConfig
{
    /// <summary>The file's path in the copy.</summary>
    public const string FileName = DbDataKit.Recovery.RecoveryFiles.RunnerGroupFile;

    /// <summary>Where a Runner's <c>logs:</c> section is kept, as a refusal of a section left in its <c>server.yaml</c> names it (<see cref="DbDataKit.Logs.LogSettings.RefuseIn"/>).</summary>
    public const string LogsKept = "runner.yaml of the Runner group's configuration folder in the console's configuration repository";

    /// <summary>The format the file names (<c>schema: runner/1</c>).</summary>
    public const string Format = "runner/2";

    public const string ChannelsKey = "channels";

    /// <summary>The section of the tasks' limits (<see cref="GroupLimits"/>).</summary>
    public const string LimitsKey = "limits";

    /// <summary>The section of the administrator's labels, by machine name (<see cref="AdminLabels(GroupConfigFile)"/>).</summary>
    public const string LabelsKey = "labels";

    /// <summary>The Gateways the group is linked with (<see cref="Gateways(GroupConfigFile)"/>): the group and https address of each (<c>gateway/edge https://gw.example.com:7810</c>).</summary>
    public const string GatewaysKey = "gateways";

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
        [LabelsKey] = GroupConfigKind.Mapping,
        [GatewaysKey] = GroupConfigKind.List,
        [LogsSection.Key] = GroupConfigKind.Mapping,
    };

    /// <summary>The entries of the Gateways the file links the group with (<see cref="DbDataKit.Trust.SuiteAddress"/>); none when it names none.</summary>
    public static IReadOnlyList<string> Gateways(GroupConfigFile file) => file.List(GatewaysKey) ?? [];

    /// <summary>The file in the copy <paramref name="copy"/>.</summary>
    public static GroupConfigFile Open(LocalConfigCopy copy) => new(copy, FileName, Format, Keys, Check);

    /// <summary>The channels the file names, or every channel of the install's channels list <paramref name="list"/> when it names none.</summary>
    public static IReadOnlyList<string> Channels(GroupConfigFile file, DbDataKit.Dialect.ReleaseChannelList list)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(list);
        return file.List(ChannelsKey) is { Count: > 0 } channels ? channels : list.Names;
    }

    /// <summary>The channels <paramref name="text"/> names under <c>channels</c>, or none when it names none or does not read (<see cref="Check"/> says why).</summary>
    public static IReadOnlyList<string> NamedChannels(string text, string source)
    {
        var (values, problem) = GroupConfigFile.Parse(text, source, Format, Keys);
        return problem is null && values.GetValueOrDefault(ChannelsKey) is IReadOnlyList<string> channels ? channels : [];
    }

    /// <summary>Why the channels <paramref name="text"/> names are not all on the install's channels list <paramref name="list"/>, naming <paramref name="source"/> and the channel; null when they are, or when the file names none.</summary>
    public static string? CheckChannels(string text, string source, DbDataKit.Dialect.ReleaseChannelList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        var (values, problem) = GroupConfigFile.Parse(text, source, Format, Keys);
        if (problem is not null || values.GetValueOrDefault(ChannelsKey) is not IReadOnlyList<string> channels) return null;
        return channels.Select(c => list.NotOnList(c, $"{source}: `{ChannelsKey}`")).FirstOrDefault(p => p is not null);
    }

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
        try
        {
            Limits(values.GetValueOrDefault(LimitsKey) as IReadOnlyDictionary<string, string>, source);
            AdminLabels(values.GetValueOrDefault(LabelsKey) as IReadOnlyDictionary<string, string>, source);
        }
        catch (GroupConfigException ex) { return ex.Message; }
        if (values.GetValueOrDefault(ChannelsKey) is IReadOnlyList<string> channels && channels.FirstOrDefault(c => !DbDataKit.Dialect.ReleaseChannelNames.IsChannelName(c)) is { } bad)
            return $"{source}: '{bad}' in `{ChannelsKey}` is not a channel name: use {DbDataKit.Dialect.ReleaseChannelNames.ChannelNameRuleText}.";
        if (values.GetValueOrDefault(GatewaysKey) is IReadOnlyList<string> gateways
            && gateways.Select(g => DbDataKit.Trust.SuiteAddress.Parse(g, DbDataKit.Trust.SuiteKinds.Gateway).Problem).FirstOrDefault(p => p is not null) is { } notGateway)
            return $"{source}: an entry in `{GatewaysKey}` is not a Gateway group's address: {notGateway}.";
        if (values.GetValueOrDefault(OutboundSettings.Key) is IReadOnlyList<string> entries)
        {
            try { OutboundList.Parse(entries, source); }
            catch (OutboundSettingsException ex) { return ex.Message; }
        }
        return LogsSection.Check(values, source);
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
                ? PackageManifestWriter.ParseDuration(t) is { } span && span > TimeSpan.Zero ? span : throw new GroupConfigException($"{Where("timeout")} is '{t}': a length of time above zero, a number and a unit (30m, 4h, 1d).")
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

    /// <summary>The administrator's labels the file gives the runners of each machine, by machine name: none when it gives none. Throws <see cref="GroupConfigException"/> when the file does not read.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> AdminLabels(GroupConfigFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return AdminLabels(file.Mapping(LabelsKey), file.FilePath);
    }

    /// <summary>
    /// The labels of the section's leaves, by machine name (<c>build-01: [gpu, site:oslo]</c>). A machine is named as the runner names its host (letters, digits, <c>-</c> and
    /// <c>_</c>, at most 63; the lookup ignores case, as Windows does); each label is <see cref="RunnerGroupApi.IsLabel"/>'s, not of a kind the runner reports about itself
    /// (<see cref="RunnerLabels.IsReportedKind"/>), and a machine has at most <see cref="RunnerGroupApi.MaxAdminLabels"/>.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> AdminLabels(IReadOnlyDictionary<string, string>? leaves, string source)
    {
        var labels = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (host, leaf) in leaves ?? new Dictionary<string, string>())
        {
            var at = $"{source}: `{LabelsKey}.{host}`";
            if (!HostRule.IsMatch(host)) throw new GroupConfigException($"{at} does not name a machine: a machine's name is letters, digits, '-' or '_', at most 63, as the runner reports its host.");
            if (labels.ContainsKey(host)) throw new GroupConfigException($"{at} names a machine twice (names are compared ignoring case).");
            if (GroupConfigFile.ListOf(leaf) is not { } entries) throw new GroupConfigException($"{at} is a list of labels, like `[gpu, site:oslo]`.");
            var wanted = new List<string>();
            foreach (var raw in entries)
            {
                var label = RunnerLabels.Normalize(raw);
                if (!RunnerGroupApi.IsLabel(label)) throw new GroupConfigException($"{at}: '{raw}' is not a label: letters, digits and . _ : = - with no spaces, at most 64, such as gpu or site:oslo.");
                if (RunnerLabels.IsReportedKind(label)) throw new GroupConfigException($"{at}: '{raw}' is a label the runner reports about itself (network:, os:, memory_limit:, cpu_limit:, odbc:); leave it out.");
                if (!wanted.Contains(label, StringComparer.Ordinal)) wanted.Add(label);
            }
            if (wanted.Count > RunnerGroupApi.MaxAdminLabels) throw new GroupConfigException($"{at} has {wanted.Count} labels; a machine takes at most {RunnerGroupApi.MaxAdminLabels}.");
            labels[host] = wanted;
        }
        return labels;
    }

    /// <summary>A function that reads the labels of one machine from the file each time it is called, for <see cref="RunnerHostSettings.AdminLabels"/>.</summary>
    public static Func<string, IReadOnlyList<string>> AdminLabelsOf(GroupConfigFile file) => host => AdminLabels(file).GetValueOrDefault(host) ?? [];

    /// <summary>
    /// Sets the labels of the runners of machine <paramref name="host"/> to exactly <paramref name="labels"/> (none removes the machine's line), in <paramref name="actor"/>'s name. The labels are checked as the
    /// file is; throws <see cref="GroupConfigException"/> naming what is wrong, and nothing is written.
    /// </summary>
    public static IReadOnlyList<string> SetAdminLabels(GroupConfigFile file, string host, IReadOnlyList<string> labels, RunnerActor actor)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(labels);
        var leaves = new Dictionary<string, string>(file.Mapping(LabelsKey) ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        foreach (var same in leaves.Keys.Where(k => string.Equals(k, host, StringComparison.OrdinalIgnoreCase)).ToList()) leaves.Remove(same);
        var wanted = labels.Select(RunnerLabels.Normalize).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (wanted.Count > 0) leaves[host] = GroupConfigFile.ListLeaf(wanted);
        var result = AdminLabels(leaves, file.FilePath);
        file.SetMapping(LabelsKey, leaves, wanted.Count > 0 ? $"Set the labels of the runners on {host}" : $"Remove the labels of the runners on {host}", AuthorOf(actor));
        return result.GetValueOrDefault(host) ?? [];
    }

    private static readonly System.Text.RegularExpressions.Regex HostRule = new("^[A-Za-z0-9][A-Za-z0-9_-]{0,62}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>The name and address a change made by <paramref name="actor"/> is recorded under in the copy, for the console's repository.</summary>
    public static GitAuthor AuthorOf(RunnerActor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var (name, email) = actor.ViaKind == "command" ? ManagementIdentity.LocalAuthor(actor.Display) : ManagementIdentity.ActorAuthor(actor.Id, actor.Display, actor.ViaId);
        return new GitAuthor(name, email);
    }
}
