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
    [property: Description("Every channel of the install, in the order the screens list them; at least one is production.")] IReadOnlyList<ChannelEntry> Channels);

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
/// A save is refused, naming the group and the channel, when a Runner group serves a channel the new list leaves out (the <c>channels</c> of its
/// <c>runner.yaml</c>): the group would stop at the next copy of its folder.
/// </para>
/// Design: docs/publishing.md#the-channels-list
/// </summary>
public sealed class ConsoleChannels(ConsoleConfigRepository config, ConsoleInstances instances)
{
    private readonly Lock _lock = new();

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
    /// <see cref="OperationFailedException"/> when a Runner group serves a channel the list leaves out.
    /// </summary>
    public ReleaseChannelList Save(IReadOnlyList<ChannelEntry> channels, ConfigActor? actor = null)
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
            Directory.CreateDirectory(config.Directory);
            System.IO.File.WriteAllText(File, ReleaseChannelsFile.Write(list));
            var written = new List<string> { File };
            written.AddRange(WriteCopies());
            config.Commit(written, $"Set the channels list: {list}", actor);
        }
        return list;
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
public sealed class ConsoleChannelOperations(ConsoleChannels? channels)
{
    public Operation<ChannelsShowInput, ChannelsShown> Show => new("channels", "show",
        "Shows the install's channels list: every channel, whether it is production, the production channel each other channel reads from, and the channel a call that names none goes to",
        EffectClass.OfflineOnly, (_, _, _) => Task.FromResult(channels!.Show()))
    {
        Needs = [Need.OnServer(OperationRoles.Viewer)],
        Text = Words,
    };

    public Operation<ChannelsSetInput, ChannelsShown> Set => new("channels", "set",
        "Stores the install's channels list and sends it to every Gateway and Runner; a list with no production channel, a channel that names no production channel to read from while there are several, or one that leaves out a channel a Runner group serves is refused naming the channel",
        EffectClass.RepoFilesOnly,
        (caller, input, _) =>
        {
            try { channels!.Save(input.Channels ?? [], ConsoleConfigRepository.Current ?? new ConfigActor(caller.Person, caller.Person)); }
            catch (ReleaseChannelListException ex) { throw new OperationFailedException(ex.Message, ex) { Code = "list" }; }
            return Task.FromResult(channels!.Show());
        })
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        Text = Words,
    };

    /// <summary>Every operation of the channels list, in the order the golden list of tools has them.</summary>
    public IReadOnlyList<Operation> All => [Show, Set];

    private static string Words(ChannelsShown shown) =>
        string.Join('\n', shown.Channels.Select(c => c.Production ? $"{c.Name}: production" : $"{c.Name}: reads from {c.ReadsFrom}"))
        + (shown.Problem is { } problem ? $"\n{problem}" : "");
}
