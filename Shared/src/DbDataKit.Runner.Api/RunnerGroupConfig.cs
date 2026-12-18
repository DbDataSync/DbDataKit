using DbDataKit.Config.Git;
using DbDataKit.Outbound;
using DbDataKit.Web.Trust;

namespace DbDataKit.Runner.Api;

/// <summary>
/// The Runner group's settings that a person chooses, in <c>runner.yaml</c> of the runner's copy of its part of the console's configuration (format
/// <c>runner/1</c>): the channels it serves, its outbound list, and whether it requires signed versions and a trial run before production. The console's
/// repository keeps the file in <c>servers/&lt;instance id&gt;/runner.yaml</c> and sends it to every instance of the group; each instance reads it from its
/// copy, so it applies them while the console is down.
/// <code>
/// schema: runner/1
/// channels: [prod, test, dev]
/// outbound:
///   - https://api.example.com
///   - tcp://db.example.com:5432
/// require_signatures: true
/// require_trial_run: true
/// </code>
/// Design: DbDataRunner/README.md#the-groups-settings
/// </summary>
public static class RunnerGroupConfig
{
    /// <summary>The file's path in the copy.</summary>
    public const string FileName = "runner.yaml";

    /// <summary>The format the file names (<c>schema: runner/1</c>).</summary>
    public const string Format = "runner/1";

    public const string ChannelsKey = "channels";

    /// <summary>Every setting of the file.</summary>
    public static IReadOnlyDictionary<string, GroupConfigKind> Keys { get; } = new Dictionary<string, GroupConfigKind>(StringComparer.Ordinal)
    {
        [ChannelsKey] = GroupConfigKind.List,
        [OutboundSettings.Key] = GroupConfigKind.List,
        [RunnerPublishing.RequireSignaturesSetting] = GroupConfigKind.Flag,
        [RunnerPublishing.RequireTrialRunSetting] = GroupConfigKind.Flag,
    };

    /// <summary>The channels a runner serves when the file names none.</summary>
    public static IReadOnlyList<string> DefaultChannels { get; } = ["prod", "dev"];

    /// <summary>The file in the copy <paramref name="copy"/>.</summary>
    public static GroupConfigFile Open(LocalConfigCopy copy) => new(copy, FileName, Format, Keys);

    /// <summary>The channels the file names, or <see cref="DefaultChannels"/> when it names none.</summary>
    public static IReadOnlyList<string> Channels(GroupConfigFile file) => file.List(ChannelsKey) is { Count: > 0 } channels ? channels : DefaultChannels;

    /// <summary>
    /// Why <paramref name="text"/> is not a <c>runner.yaml</c> a runner can run from, naming the file and the line; null when it is. Besides the format, each
    /// channel is a name (a letter, then letters, digits, <c>_</c>, <c>.</c> or <c>-</c>) and each outbound entry is a destination.
    /// </summary>
    public static string? Check(string text, string source)
    {
        var (values, problem) = GroupConfigFile.Parse(text, source, Format, Keys);
        if (problem is not null) return problem;
        if (values.GetValueOrDefault(ChannelsKey) is IReadOnlyList<string> channels && channels.FirstOrDefault(c => !PackageManifestValidator.NameRule.IsMatch(c)) is { } bad)
            return $"{source}: '{bad}' in `{ChannelsKey}` is not a channel name: use 1 to 64 lowercase letters, digits, '-' or '_', starting with a letter or digit.";
        if (values.GetValueOrDefault(OutboundSettings.Key) is IReadOnlyList<string> entries)
        {
            try { OutboundList.Parse(entries, source); }
            catch (OutboundSettingsException ex) { return ex.Message; }
        }
        return null;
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
