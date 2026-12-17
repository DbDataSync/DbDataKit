namespace DbDataKit.Recovery;

/// <summary>
/// One kind of configuration a part of the suite keeps: what it holds, whether the console's configuration repository manages it centrally, and what
/// backs it up. The console's Configuration screen rolls the reports of every server up by these kinds.
/// Design: docs/configuration.md#the-consoles-restore-screens
/// </summary>
/// <param name="Id">The kind as a report names it, such as <c>settings-file</c>.</param>
/// <param name="Title">Its name on the screen.</param>
/// <param name="Holds">What it holds.</param>
/// <param name="Central">Whether the console's configuration repository is its source, so a server's files of this kind are a copy of it.</param>
/// <param name="BackedUpBy">What backs it up.</param>
public sealed record RecoveryConfigKind(string Id, string Title, string Holds, bool Central, string BackedUpBy);

/// <summary>Every kind of configuration a report names.</summary>
public static class RecoveryConfigKinds
{
    public const string HostSettings = "host-settings";
    public const string SettingsFile = "settings-file";
    public const string StateVariables = "state-variables";
    public const string ConfigRepository = "config-repository";
    public const string ConfigCopy = "config-copy";
    public const string Instances = "instances";
    public const string ConnectionsFolder = "connections-folder";
    public const string GatewaysList = "gateways-list";
    public const string StateSettings = "state-settings";
    public const string Projects = "projects";

    /// <summary>Every kind, in the order the screen lists them.</summary>
    public static IReadOnlyList<RecoveryConfigKind> All { get; } =
    [
        new(HostSettings, "The host's settings file", "`host.yaml`: the services and their images, the platform, the network mode, the master key's protection, published ports and the state section.", false,
            "nothing; an upgrade keeps a copy until it is finished. Copy it by hand."),
        new(SettingsFile, "A service's settings file", "its listen addresses, its `state:` section and the settings of its own modules.", false,
            "nothing; copy the service's data folder."),
        new(StateVariables, "The state variables", "the state database of a service installed without the host: `DBDATAKIT_STATE_<SERVICE>_ENGINE` and `_CONNECTION`.", false,
            "nothing; note them with the install."),
        new(ConfigRepository, "The console's configuration repository", "connections, the agent policy, bindings, agents and skills, and each server's part, as a git repository.", true,
            "git history on the console's machine; push it to a remote or copy the console's volume."),
        new(ConfigCopy, "A server's copy of the central configuration", "the part of the console's configuration repository the server uses, kept so it runs while the console is down.", true,
            "the console's configuration repository: a server that lost its copy is sent it again."),
        new(Instances, "The servers the console manages", "`instances.yaml`: each server's address, the fingerprint of its certificate and the ceiling of its roles.", false,
            "a copy of the console's volume."),
        new(ConnectionsFolder, "The Runner's own connections", "connection files of the Runner's own, which win over a copy the console sent.", false,
            "nothing; copy the Runner's volume."),
        new(GatewaysList, "The Gateways a Runner tells", "`gateways.json`: the Gateways it tells when a task wrote data.", false,
            "nothing; copy the Runner's volume."),
        new(Projects, "The Workspace's projects", "each project as a git repository, and each workspace as a worktree of one. They are content, not settings, and a restore needs them.", false,
            "each project's git history; push each project to a remote of your own."),
        new(StateSettings, "Settings kept in the state", "settings of the group kept in its state database, such as the outbound list and `require_signatures`.", false,
            "`state backup`."),
    ];

    /// <summary>The kind <paramref name="id"/>, or null.</summary>
    public static RecoveryConfigKind? Find(string? id) => All.FirstOrDefault(k => k.Id == id);
}
