using System.ComponentModel;
using DbDataKit.Cli;
using DbDataKit.Connections.Bindings;
using DbDataKit.Dialect;
using DbDataKit.Operations;
using DbDataKit.Trust;
using DbDataKit.Web;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>One channel of the install's lifecycle, as the operations show and take it.</summary>
public sealed record ChannelEntry(
    [property: Description("The channel's name: 1 to 64 lowercase letters, digits, '-' or '_', starting with a letter or digit.")] string Name,
    [property: Description("What sort of stage the channel is: development, test or production. Every rule that treats production differently applies to a channel of kind production.")] string Kind,
    [property: Description("The channels of the same lifecycle whose data a deployment in this channel may read. It only allows: it refuses nothing. Until deployments fill every connection slot, a read slot this channel leaves unbound uses the binding of the first production channel named here, with the read login only.")] IReadOnlyList<string>? MayRead = null);

/// <summary>The input of <c>channels show</c>.</summary>
public sealed record ChannelsShowInput;

/// <summary>The input of <c>channels set</c>.</summary>
public sealed record ChannelsSetInput(
    [property: Description("Every channel of the install's lifecycle, in the order the screens list them; at least one is of kind production.")] IReadOnlyList<ChannelEntry> Channels,
    [property: Description("True to save a list that leaves out a channel the list holds now. Without it such a save is not made: the answer is a warning, code 'confirm', naming each channel and what stays stored under it.")] bool ConfirmLeaving = false);

/// <summary>The install's lifecycle as the console holds it.</summary>
public sealed record ChannelsShown(
    [property: Description("Every channel, in the list's order, each with its kind and the channels it may read.")] IReadOnlyList<ChannelEntry> Channels,
    [property: Description("The channel a publish or a read that names no channel goes to (prod); null when the install has no channel of that name.")] string? ChannelWhenNoneNamed,
    [property: Description("Why lifecycles/default.yaml does not read, or why the console refuses its configuration repository's channels (the retired channels.yaml is there), naming the file; null when it reads. While it does not read, the list shown is a new install's.")] string? Problem);

/// <summary>
/// The install's lifecycle in the console: <c>lifecycles/default.yaml</c> (format <c>lifecycle/1</c>, <see cref="LifecycleFile"/>) in the console's
/// configuration repository. The console writes a new install's lifecycle there when the repository has none, and copies it into the configuration folder of
/// every Gateway and Runner (<c>servers/&lt;instance id&gt;/lifecycles/default.yaml</c>), which sends it to the server with the rest of its folder, so every
/// server decides the same way whether a channel is production. The console's own rules and the screens read the lifecycle from here (<c>GET /api/channels</c>);
/// the Workspace screens read it through the console too.
/// <para>
/// The channels list of an earlier release, <c>channels.yaml</c>, is not read: while the repository holds it, every rule that reads the channels refuses,
/// naming it, and saving the Channels page writes the lifecycle and deletes it.
/// </para>
/// <para>
/// A channel cannot be renamed: the Runner's and the Gateway's stored records (task state, progress, app instances) name a channel by its name. A save that leaves out a
/// channel of the list as it is now and adds one the list does not hold is refused as a rename (<see cref="RenameRefusal"/>); a save that only adds, or only leaves out, goes on.
/// A save that leaves out a channel waits for the person's confirmation: what the Gateways and Runners hold under that name stays under it (<see cref="LeavingWarning"/>).
/// A save is refused, naming the group and the channel, when a Runner group serves a channel the new list leaves out (the <c>channels</c> of its
/// <c>runner.yaml</c>): the group would stop at the next copy of its folder.
/// </para>
/// Design: docs/publishing.md#the-lifecycle
/// </summary>
public sealed class ConsoleChannels(ConsoleConfigRepository config, ConsoleInstances instances)
{
    private readonly Lock _lock = new();

    /// <summary>The console's configuration repository, which holds the file and each server's configuration folder.</summary>
    public string ConfigDirectory => config.Directory;

    /// <summary>The lifecycle file in the console's repository.</summary>
    public string File => LifecycleFile.PathIn(config.Directory);

    /// <summary>The retired channels list in the console's repository, refused while it is there.</summary>
    public string RetiredFile => Path.Combine(config.Directory, LifecycleFile.RetiredFileName);

    /// <summary>The lifecycle as it is now. A file that does not read, and the retired <c>channels.yaml</c>, throw <see cref="ReleaseChannelListException"/> naming the file.</summary>
    public ReleaseChannelList Current => LifecycleFile.Read(config.Directory);

    /// <summary>The list and whether it reads, for the screens: a file that does not read is shown with its problem, and a new install's list in its place.</summary>
    public ChannelsShown Show()
    {
        ReleaseChannelList list;
        string? problem = null;
        try { list = Current; }
        catch (ReleaseChannelListException ex)
        {
            // recovery: the screen shows the problem and a new install's list; every rule that reads Current refuses with the same message
            problem = ex.Message;
            list = ReleaseChannelList.Default;
        }
        return new ChannelsShown([.. list.Channels.Select(Entry)], list.ChannelWhenNoneNamedOrNull(), problem);
    }

    /// <summary>The operations' form of <paramref name="channel"/>.</summary>
    public static ChannelEntry Entry(ReleaseChannel channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return new ChannelEntry(channel.Name, channel.Kind, channel.MayRead);
    }

    /// <summary>
    /// Stores <paramref name="channels"/> as the install's lifecycle, deletes the retired <c>channels.yaml</c> when the repository holds it, writes the copy
    /// into each Gateway's and Runner's configuration folder, and commits them in the name of <paramref name="actor"/>. Throws
    /// <see cref="ReleaseChannelListException"/> for a list that breaks a rule, and <see cref="OperationFailedException"/> when the list leaves out a channel and adds
    /// another (code <c>rename</c>, with <see cref="RenameRefusal"/> as its message), when a Runner group serves a channel the list leaves out, or (code <c>confirm</c>, with <see cref="LeavingWarning"/> as its message) when the list leaves out a channel of the list as it is
    /// now and <paramref name="confirmLeaving"/> is false.
    /// </summary>
    public ReleaseChannelList Save(IReadOnlyList<ChannelEntry> channels, ConfigActor? actor = null, bool confirmLeaving = false)
    {
        ArgumentNullException.ThrowIfNull(channels);
        var list = ReleaseChannelList.Create(channels.Select(c => (c.Name?.Trim() ?? "", c.Kind?.Trim() ?? "",
            (IReadOnlyList<string>?)[.. (c.MayRead ?? []).Select(r => r?.Trim() ?? "").Where(r => r.Length > 0)])), "The channels list");
        lock (_lock)
        {
            var before = Held();
            if (before is not null && RenameRefusal(before, list) is { } rename)
                throw new OperationFailedException(rename) { Reason = OperationFailures.Conflict, Code = RenameCode };
            foreach (var runner in instances.All().Where(i => i.Kind == SuiteKinds.Runner))
            {
                var groupFile = Path.Combine(config.Directory, ConsoleConfigRepository.ServersFolder.TrimEnd('/'), runner.InstanceId, DbDataKit.Runner.Api.RunnerGroupConfig.FileName);
                if (!System.IO.File.Exists(groupFile)) continue;
                var text = System.IO.File.ReadAllText(groupFile);
                if (DbDataKit.Runner.Api.RunnerGroupConfig.CheckChannels(text, $"The Runner {runner.Name}'s runner.yaml", list) is { } served)
                    throw new OperationFailedException($"{served} Take the channel off the Runner group's channels first (its Server settings screen), then change the list.") { Reason = OperationFailures.Conflict, Code = "served" };
            }
            // after the refusals no confirmation can lift, so the person confirms only a save that can go on
            if (!confirmLeaving && before is not null && LeavingWarning(before, list) is { } leaving)
                throw new OperationFailedException(leaving) { Reason = OperationFailures.Conflict, Code = ConfirmCode };
            var written = WriteOwn(list);
            written.AddRange(WriteCopies());
            config.Commit(written, $"Set the channels of the lifecycle {list.Lifecycle}: {list}", actor);
        }
        return list;
    }

    // the lifecycle file, and the retired channels list taken away: the paths changed, for the commit
    private List<string> WriteOwn(ReleaseChannelList list)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File)!);
        System.IO.File.WriteAllText(File, LifecycleFile.Write(list));
        var written = new List<string> { File };
        if (System.IO.File.Exists(RetiredFile))
        {
            System.IO.File.Delete(RetiredFile);
            written.Add(RetiredFile);
        }
        return written;
    }

    /// <summary>The code of the warning a save that leaves out a channel answers: nothing is saved until the call is made again with the confirmation.</summary>
    public const string ConfirmCode = "confirm";

    /// <summary>The code of the refusal of a save that leaves out a channel and adds another: a channel cannot be renamed.</summary>
    public const string RenameCode = "rename";

    /// <summary>
    /// Why a save of <paramref name="after"/> is refused as a rename, or null when it only adds channels to <paramref name="before"/>, only leaves channels out, or neither:
    /// the channels it leaves out and the ones it adds, and the three steps that put the new channel in the old one's place.
    /// Design: docs/publishing.md#the-lifecycle
    /// </summary>
    public static string? RenameRefusal(ReleaseChannelList before, ReleaseChannelList after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var leaving = before.Names.Where(n => !after.Contains(n)).ToList();
        var adding = after.Names.Where(n => !before.Contains(n)).ToList();
        if (leaving.Count == 0 || adding.Count == 0) return null;
        static string Names(List<string> names) => string.Join(", ", names.Select(n => $"'{n}'"));
        var (old, added) = (leaving[0], adding[0]);
        return $"The list leaves out {Names(leaving)} and adds {Names(adding)} in one save. A channel can't be renamed. To put '{added}' in place of '{old}': "
            + $"save the list with '{added}' added; save it again without '{old}'; then move each item left under '{old}' to '{added}' "
            + "(Move under \"Left under channels off the list\" on this page, or channel-orphan move).";
    }

    /// <summary>
    /// What a save of <paramref name="after"/> leaves behind, or null when it keeps every channel of <paramref name="before"/>: each channel it leaves out, and what
    /// stays stored under that name on the Gateways and Runners. Nothing moves to another channel.
    /// Design: docs/publishing.md#the-lifecycle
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
    /// Writes a new install's lifecycle when the repository holds neither it nor the retired <c>channels.yaml</c>, then brings the copy in each Gateway's and
    /// Runner's configuration folder in line with the console's file and commits what it changed; a server that joined since the last save gets its copy here,
    /// and an earlier copy of the retired channels list is taken away. Called when the console starts and before each pass of the configuration's distribution.
    /// Nothing is copied while the console's channels do not read.
    /// </summary>
    public void KeepCopies()
    {
        lock (_lock)
        {
            var written = new List<string>();
            if (!System.IO.File.Exists(File) && !System.IO.File.Exists(RetiredFile)) written.AddRange(WriteOwn(ReleaseChannelList.Default));
            var reads = true;
            try { _ = Current; }
            catch (ReleaseChannelListException)
            {
                // recovery: the Channels page and every rule that reads the channels name the problem; the servers keep the copy they hold
                reads = false;
            }
            if (reads) written.AddRange(WriteCopies());
            if (written.Count > 0) config.Commit(written, "Copy the install's lifecycle into the servers' configuration folders", ConfigActor.Console);
        }
    }

    // the copy in each Gateway's and Runner's folder: the console's file as it is, and no copy of the retired channels list
    private List<string> WriteCopies()
    {
        var text = System.IO.File.ReadAllText(File);
        var written = new List<string>();
        foreach (var server in instances.All().Where(i => i.Kind is SuiteKinds.Runner or SuiteKinds.Gateway))
        {
            var folder = Path.Combine(config.Directory, ConsoleConfigRepository.ServersFolder.TrimEnd('/'), server.InstanceId);
            var copy = LifecycleFile.PathIn(folder);
            var held = System.IO.File.Exists(copy) ? System.IO.File.ReadAllText(copy) : null;
            if (held != text)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                System.IO.File.WriteAllText(copy, text);
                written.Add(copy);
            }
            var retired = Path.Combine(folder, LifecycleFile.RetiredFileName);
            if (System.IO.File.Exists(retired))
            {
                System.IO.File.Delete(retired);
                written.Add(retired);
            }
        }
        return written;
    }
}

/// <summary>
/// The install's lifecycle as operations, for the console's Channels settings card, the screens that ask which channels are production, and agents:
/// <c>channels show</c> (viewer) and <c>channels set</c> (administrator). A change is committed in the name of the person the call runs for, and the commit
/// starts a pass that sends each Gateway and Runner its configuration folder.
/// Design: docs/publishing.md#the-lifecycle
/// </summary>
/// <param name="channels">The console's list; null only to describe the operations with no console running.</param>
/// <param name="orphans">What is left under channels off the list; null only to describe the operations with no console running.</param>
public sealed class ConsoleChannelOperations(ConsoleChannels? channels, ConsoleChannelOrphans? orphans = null)
{
    public Operation<ChannelsShowInput, ChannelsShown> Show => new("channels", "show",
        "Shows the install's lifecycle: every channel with its kind (development, test or production) and the channels whose data it may read, and the channel a call that names none goes to",
        EffectClass.OfflineOnly, (_, _, _) => Task.FromResult(channels!.Show()))
    {
        Needs = [Need.OnServer(OperationRoles.Viewer)],
        Text = Words,
    };

    public Operation<ChannelsSetInput, ChannelsShown> Set => new("channels", "set",
        "Stores the channels of the install's lifecycle (lifecycles/default.yaml) and sends it to every Gateway and Runner; a channel can't be renamed, so a list that leaves out a channel and adds another is refused (add the new channel in one save, leave the old one out in the next, then channel-orphan move); a list that leaves out a channel waits for confirm_leaving (what is stored under that name stays there), and a list with no channel of kind production, a kind that is not development, test or production, a may_read that names a channel not on the list, or one that leaves out a channel a Runner group serves is refused naming the channel",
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
        string.Join('\n', shown.Channels.Select(c => c.MayRead is { Count: > 0 } reads ? $"{c.Name}: {c.Kind}, may read {string.Join(", ", reads)}" : $"{c.Name}: {c.Kind}"))
        + (shown.Problem is { } problem ? $"\n{problem}" : "");
}
