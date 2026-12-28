using System.ComponentModel;
using DbDataKit.Cli;
using DbDataKit.Connections.Bindings;
using DbDataKit.Dialect;
using DbDataKit.Operations;
using DbDataKit.Trust;
using DbDataKit.Web;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>One channel of the install's channels list, as the operations show and take it.</summary>
public sealed record ChannelEntry(
    [property: Description("The channel's name: 1 to 64 lowercase letters, digits, '-' or '_', starting with a letter or digit.")] string Name,
    [property: Description("True when the channel is production: its bindings use production's connections, and every rule that treats production differently applies to it.")] bool Production = false,
    [property: Description("For a channel that is not production, the production channel its read slots fall back to; it may be left out when the list has one production channel.")] string? ReadsFrom = null);

/// <summary>The input of <c>channels show</c>.</summary>
public sealed record ChannelsShowInput;

/// <summary>The input of <c>channels set</c>.</summary>
public sealed record ChannelsSetInput(
    [property: Description("Every channel of the install, in the order the screens list them; at least one is production.")] IReadOnlyList<ChannelEntry> Channels,
    [property: Description("True to save a list that leaves out a channel the list holds now (a rename leaves out the old name). Without it such a save is not made: the answer is a warning, code 'confirm', naming each channel and what stays stored under it.")] bool ConfirmLeaving = false);

/// <summary>The install's channels list as the console holds it.</summary>
public sealed record ChannelsShown(
    [property: Description("Every channel, in the list's order, each with whether it is production and, for another channel, the production channel it reads from.")] IReadOnlyList<ChannelEntry> Channels,
    [property: Description("The channel a publish or a read that names no channel goes to (prod); null when the install has no channel of that name.")] string? ChannelWhenNoneNamed,
    [property: Description("True when the console holds no channels.yaml and the list is the one a new install starts with.")] bool IsDefault,
    [property: Description("Why channels.yaml does not read, naming the file and the line; null when it reads. While it does not read, the list shown is the default one.")] string? Problem);

/// <summary>
/// The install's channels list in the console: <c>channels.yaml</c> (format <c>channels/1</c>, <see cref="ReleaseChannelsFile"/>) at the root of the console's
/// configuration repository. The console copies it into the configuration folder of every Gateway and Runner (<c>servers/&lt;instance id&gt;/channels.yaml</c>),
/// which sends it to the server with the rest of its folder, so every server decides the same way whether a channel is production. The console's own rules
/// and the screens read the list from here (<c>GET /api/channels</c>); the Workspace screens read it through the console too.
/// <para>
/// A save that leaves out a channel of the list as it is now (a removal, or a rename, which is a removal and an addition) waits for the person's confirmation:
/// what the Gateways and Runners hold under that name stays under it (<see cref="LeavingWarning"/>).
/// A save is refused, naming the group and the channel, when a Runner group serves a channel the new list leaves out (the <c>channels</c> of its
/// <c>runner.yaml</c>): the group would stop at the next copy of its folder.
/// </para>
/// Design: docs/publishing.md#the-channels-list
/// </summary>
public sealed class ConsoleChannels(ConsoleConfigRepository config, ConsoleInstances instances)
{
    private readonly Lock _lock = new();

    /// <summary>The console's configuration repository, which holds the file and each server's configuration folder.</summary>
    public string ConfigDirectory => config.Directory;

    /// <summary>The file in the console's repository.</summary>
    public string File => Path.Combine(config.Directory, ReleaseChannelsFile.FileName);

    /// <summary>The list as it is now: the file's, or <see cref="ReleaseChannelList.Default"/> while the console holds none. A file that does not read throws <see cref="ReleaseChannelListException"/> naming it.</summary>
    public ReleaseChannelList Current => ReleaseChannelsFile.Read(config.Directory);

    /// <summary>The list and whether it reads, for the screens: a file that does not read is shown with its problem, and the default list in its place.</summary>
    public ChannelsShown Show()
    {
        var isDefault = !System.IO.File.Exists(File);
        ReleaseChannelList list;
        string? problem = null;
        try { list = Current; }
        catch (ReleaseChannelListException ex)
        {
            // recovery: the screen shows the problem and the default list; every rule that reads Current refuses with the same message
            problem = ex.Message;
            list = ReleaseChannelList.Default;
        }
        return new ChannelsShown([.. list.Channels.Select(c => new ChannelEntry(c.Name, c.Production, c.ReadsFrom))], list.ChannelWhenNoneNamedOrNull(), isDefault, problem);
    }

    /// <summary>
    /// Stores <paramref name="channels"/> as the install's list, writes its copy into each Gateway's and Runner's configuration folder, and commits both in
    /// the name of <paramref name="actor"/>. Throws <see cref="ReleaseChannelListException"/> for a list that breaks a rule, and
    /// <see cref="OperationFailedException"/> when a Runner group serves a channel the list leaves out, or (code <c>confirm</c>, with <see cref="LeavingWarning"/> as its
    /// message) when the list leaves out a channel of the list as it is now and <paramref name="confirmLeaving"/> is false.
    /// </summary>
    public ReleaseChannelList Save(IReadOnlyList<ChannelEntry> channels, ConfigActor? actor = null, bool confirmLeaving = false)
    {
        ArgumentNullException.ThrowIfNull(channels);
        var list = ReleaseChannelList.Create(channels.Select(c => (c.Name?.Trim() ?? "", c.Production, string.IsNullOrWhiteSpace(c.ReadsFrom) ? null : c.ReadsFrom.Trim())), "The channels list");
        lock (_lock)
        {
            foreach (var runner in instances.All().Where(i => i.Kind == SuiteKinds.Runner))
            {
                var groupFile = Path.Combine(config.Directory, ConsoleConfigRepository.ServersFolder.TrimEnd('/'), runner.InstanceId, DbDataKit.Runner.Api.RunnerGroupConfig.FileName);
                if (!System.IO.File.Exists(groupFile)) continue;
                var text = System.IO.File.ReadAllText(groupFile);
                if (DbDataKit.Runner.Api.RunnerGroupConfig.CheckChannels(text, $"The Runner {runner.Name}'s runner.yaml", list) is { } served)
                    throw new OperationFailedException($"{served} Take the channel off the Runner group's channels first (its Server settings screen), then change the list.") { Reason = OperationFailures.Conflict, Code = "served" };
            }
            // after the refusals no confirmation can lift, so the person confirms only a save that can go on
            if (!confirmLeaving && Held() is { } before && LeavingWarning(before, list) is { } leaving)
                throw new OperationFailedException(leaving) { Reason = OperationFailures.Conflict, Code = ConfirmCode };
            Directory.CreateDirectory(config.Directory);
            System.IO.File.WriteAllText(File, ReleaseChannelsFile.Write(list));
            var written = new List<string> { File };
            written.AddRange(WriteCopies());
            config.Commit(written, $"Set the channels list: {list}", actor);
        }
        return list;
    }

    /// <summary>The code of the warning a save that leaves out a channel answers: nothing is saved until the call is made again with the confirmation.</summary>
    public const string ConfirmCode = "confirm";

    /// <summary>
    /// What a save of <paramref name="after"/> leaves behind, or null when it keeps every channel of <paramref name="before"/>: each channel it leaves out, and what
    /// stays stored under that name on the Gateways and Runners. Nothing moves to a new name, so a rename leaves all of it under the old one.
    /// Design: docs/publishing.md#the-channels-list
    /// </summary>
    public static string? LeavingWarning(ReleaseChannelList before, ReleaseChannelList after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var leaving = before.Names.Where(n => !after.Contains(n)).ToList();
        if (leaving.Count == 0) return null;
        var names = string.Join(", ", leaving.Select(n => $"'{n}'"));
        var it = leaving.Count == 1 ? "that name" : "those names";
        return $"The list leaves out {names}. Nothing stored under {it} is renamed or moved. On each Runner, the package versions published to it and their connection "
            + "bindings stay, and their tasks no longer run. On each Gateway, the versions published to it stay; an app instance that runs it keeps serving the "
            + "version it serves, and the task actions of its views are refused until it is saved on a channel of the list. In the console's bindings.yml, the delivery "
            + $"and model bindings under {it} stay. This names what may be stored, not each item: once the list is saved, the Channels page lists each item "
            + "left under a channel off the list (channel-orphan list), and moves it to a channel of the list or removes it.";
    }

    // the list as the file holds it now, or null when the file does not read (a save then replaces it, and there is no list to compare with)
    private ReleaseChannelList? Held()
    {
        try { return Current; }
        catch (ReleaseChannelListException)
        {
            // recovery: a file that does not read holds no channels a person could lose; the save replaces it
            return null;
        }
    }

    /// <summary>
    /// Brings the copy of the list in each Gateway's and Runner's configuration folder in line with the console's file, and commits what it changed;
    /// a server that joined since the last save gets its copy here. Called before each pass of the configuration's distribution. Nothing is written while
    /// the console's file does not read.
    /// </summary>
    public void KeepCopies()
    {
        lock (_lock)
        {
            if (System.IO.File.Exists(File) && ReleaseChannelsFile.Check(System.IO.File.ReadAllText(File), File) is not null) return;
            var written = WriteCopies();
            if (written.Count > 0) config.Commit(written, "Copy the channels list into the servers' configuration folders", ConfigActor.Console);
        }
    }

    // the copy in each Gateway's and Runner's folder: the console's file as it is, or no copy while the console holds none (the server then uses the default list)
    private List<string> WriteCopies()
    {
        var text = System.IO.File.Exists(File) ? System.IO.File.ReadAllText(File) : null;
        var written = new List<string>();
        foreach (var server in instances.All().Where(i => i.Kind is SuiteKinds.Runner or SuiteKinds.Gateway))
        {
            var copy = Path.Combine(config.Directory, ConsoleConfigRepository.ServersFolder.TrimEnd('/'), server.InstanceId, ReleaseChannelsFile.FileName);
            var held = System.IO.File.Exists(copy) ? System.IO.File.ReadAllText(copy) : null;
            if (held == text) continue;
            if (text is null) System.IO.File.Delete(copy);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                System.IO.File.WriteAllText(copy, text);
            }
            written.Add(copy);
        }
        return written;
    }
}

/// <summary>
/// The install's channels list as operations, for the console's Channels settings card, the screens that ask which channels are production, and agents:
/// <c>channels show</c> (viewer) and <c>channels set</c> (administrator). A change is committed in the name of the person the call runs for, and the commit
/// starts a pass that sends each Gateway and Runner its configuration folder.
/// Design: docs/publishing.md#the-channels-list
/// </summary>
/// <param name="channels">The console's list; null only to describe the operations with no console running.</param>
/// <param name="orphans">What is left under channels off the list; null only to describe the operations with no console running.</param>
public sealed class ConsoleChannelOperations(ConsoleChannels? channels, ConsoleChannelOrphans? orphans = null)
{
    public Operation<ChannelsShowInput, ChannelsShown> Show => new("channels", "show",
        "Shows the install's channels list: every channel, whether it is production, the production channel each other channel reads from, and the channel a call that names none goes to",
        EffectClass.OfflineOnly, (_, _, _) => Task.FromResult(channels!.Show()))
    {
        Needs = [Need.OnServer(OperationRoles.Viewer)],
        Text = Words,
    };

    public Operation<ChannelsSetInput, ChannelsShown> Set => new("channels", "set",
        "Stores the install's channels list and sends it to every Gateway and Runner; a list that leaves out a channel waits for confirm_leaving (what is stored under that name stays there), and a list with no production channel, a channel that names no production channel to read from while there are several, or one that leaves out a channel a Runner group serves is refused naming the channel",
        EffectClass.RepoFilesOnly,
        (caller, input, _) =>
        {
            try { channels!.Save(input.Channels ?? [], ConsoleConfigRepository.Current ?? new ConfigActor(caller.Person, caller.Person), input.ConfirmLeaving); }
            catch (ReleaseChannelListException ex) { throw new OperationFailedException(ex.Message, ex) { Code = "list" }; }
            return Task.FromResult(channels!.Show());
        })
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        Text = Words,
    };

    public Operation<ChannelOrphanListInput, ChannelOrphans> OrphanList => new("channel-orphan", "list",
        "Lists what is left under a channel the channels list does not hold: the versions served or staged and the slot bindings on each Gateway and Runner, a Gateway's app instances, the channels a Runner group serves and the console's own bindings, each with its server and channel; a server that does not answer is named",
        EffectClass.OfflineOnly, (caller, _, ct) => orphans!.ListAsync(caller.Person, ct))
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        Text = OrphanWords,
    };

    /// <summary>
    /// The traits of moving and removing what is left under a channel off the list: they change what the Gateways and Runners serve and run on data (a version served or retired, a package activated
    /// in production after its preflight, a channel a Runner group serves), as starting or pausing a task does, and hand the caller no row of it.
    /// </summary>
    private const Traits OrphanChange = Traits.ReadsDefinitions | Traits.WritesDefinitions | Traits.WritesData;

    public Operation<ChannelOrphanInput, ChannelOrphanDone> OrphanMove => new("channel-orphan", "move",
        "Moves one item channel-orphan list gives to a channel of the list: a version is promoted there with its signature and retired from the old channel, a binding is written there and taken out of the old one, an app instance is saved with the new channel. A move into a production channel warns, and a Runner package goes there staged, checked by its preflight and then activated",
        EffectClass.TargetDataWrites, (caller, input, ct) => orphans!.MoveAsync(input, caller.Person, ct))
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        TargetInput = ["name"],
        ChannelInput = "to",
        Traits = OrphanChange,
        Text = d => d.Warning is { } warning ? $"{warning} {d.Done}" : d.Done,
    };

    public Operation<ChannelOrphanInput, ChannelOrphanDone> OrphanRemove => new("channel-orphan", "remove",
        "Removes one item channel-orphan list gives: a version is retired from the channel, a binding taken out, an app instance removed, a channel taken off the Runner group's channels",
        EffectClass.TargetDataWrites, (caller, input, ct) => orphans!.RemoveAsync(input, caller.Person, ct))
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        TargetInput = ["name"],
        Traits = OrphanChange | Traits.Deletes,
        Text = d => d.Done,
    };

    /// <summary>Every operation of the channels list, in the order the golden list of tools has them.</summary>
    public IReadOnlyList<Operation> All => [Show, Set, OrphanList, OrphanMove, OrphanRemove];

    private static string OrphanWords(ChannelOrphans found) =>
        string.Join('\n', found.Items.Select(i => $"{i.ServerName} '{i.Channel}': {i.What} {(i.Kind is null ? "" : i.Kind + " ")}{i.Name}{(i.Slot is null ? "" : " " + i.Slot)} ({i.Detail})")
            .Concat(found.NotRead.Select(n => $"not read: {n.Problem}"))) is { Length: > 0 } text ? text : "Nothing is left under a channel off the list.";

    private static string Words(ChannelsShown shown) =>
        string.Join('\n', shown.Channels.Select(c => c.Production ? $"{c.Name}: production" : $"{c.Name}: reads from {c.ReadsFrom}"))
        + (shown.Problem is { } problem ? $"\n{problem}" : "");
}
