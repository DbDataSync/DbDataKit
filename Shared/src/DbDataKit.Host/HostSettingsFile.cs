using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DbDataKit.Config.Yaml;
using DbDataKit.Dialect;
using DbDataKit.Hosting.Startup;
using DbDataKit.Outbound;
using DbDataKit.Sandbox;
using DbDataKit.Web.Trust;

namespace DbDataKit.Host;

/// <summary>
/// The host service's settings file, <c>/etc/dbdatakit/host.yaml</c> by default. A key the host does not take, a value of the wrong kind or another
/// schema fails naming the file, the line and the key.
/// <code>
/// schema: host/1
/// platform: /var/run/docker.sock          # rootful Podman: /run/podman/podman.sock
/// folders: /etc/dbdatakit                 # each service's host folder is folders/&lt;service&gt;, mounted at /data
/// watch_seconds: 5                        # how often the host looks at its containers
/// services:                               # the services this machine runs
///   console:
///     image: ghcr.io/&lt;owner&gt;/dbdatakit-console@sha256:&lt;digest&gt;
///     publish: [7800]                     # ports of the container published on the machine's addresses
///   runner:
///     image: ghcr.io/&lt;owner&gt;/dbdatakit-runner@sha256:&lt;digest&gt;
///     group: eu                           # the Runner's group, written into its server.yaml before it starts; default main
/// state:                                  # the state database of every service: no login and no password in it
///   engine: postgres                      # or sqlserver
///   connection: "Host=db.example.com;Port=5432;Database=dbdatakit"
///   # or, in place of connection, a PostgreSQL container the host starts and makes each service's login in:
///   # image: postgres@sha256:&lt;digest&gt;
/// vault:                                  # the image of a zone's OpenBao node, run when the trust policy names this machine for one
///   image: quay.io/openbao/openbao@sha256:&lt;digest&gt;
///   backup_directory: /backup/vault       # where the host keeps a snapshot of the zone's cluster each day; none kept when unset
/// runtime: ghcr.io/&lt;owner&gt;/dbdatakit-runtime@sha256:&lt;digest&gt;   # the image of sandboxed runs
/// network: gateway                        # or relay (the default): the services' only way out is the egress sidecar
/// egress: ghcr.io/&lt;owner&gt;/dbdatakit-egress@sha256:&lt;digest&gt;     # the egress sidecar's image
/// prefix: dbdatakit                       # the start of the names of the host's containers, volumes and networks
/// console:                                # a console on another machine, written by `dbdatakit join`; never beside services.console
///   address: https://console.example.com:7802    # the console's listener for peers
///   suite_root: sha256:&lt;64 hex digits&gt;   # the suite's root, which the console's certificate chains to on every call
///   machine: runner-1.example.com         # where the console calls this machine's services
/// # on Windows, with the services in the VM keeper's VM: `platform: vm`, `folders`, `front` and `watch_seconds` only; the VM's host names the rest
/// channel:                                # in the VM keeper's VM, with the host in its own image: the channel its container serves
///   listen: vsock                         # or tcp, with from: the keeper's address, the one address it takes connections from
/// front:                                  # Windows: the names the front answers on, each with its certificate of the machine's store
///   - name: suite.example.com
///     certificate: CN=suite.example.com   # or the certificate's thumbprint (40 hex digits)
/// </code>
/// Design: docs/host-service.md#the-settings-file
/// </summary>
public static partial class HostSettingsFile
{
    /// <summary>The schema this host reads; a file of another fails naming both.</summary>
    public const string Schema = "host/1";

    /// <summary>Where the host reads its settings unless told otherwise.</summary>
    public const string DefaultPath = DefaultFolders + "/" + DbDataKit.Hosting.Startup.HostFolderNames.SettingsFile;

    /// <summary>The folder of the services' host folders unless the file names another.</summary>
    public const string DefaultFolders = DbDataKit.Hosting.Startup.HostFolderNames.DefaultRoot;

    /// <summary>Where the host on Windows reads its settings unless told otherwise.</summary>
    public const string WindowsDefaultPath = WindowsDefaultFolders + @"\" + DbDataKit.Hosting.Startup.HostFolderNames.SettingsFile;

    /// <summary>The host's folder on Windows, which holds the VM keeper's VM (<c>vm</c>), unless the file names another.</summary>
    public const string WindowsDefaultFolders = @"C:\ProgramData\DbDataKit";

    /// <summary>Where the host of this machine reads its settings unless told otherwise: <see cref="WindowsDefaultPath"/> on Windows, <see cref="DefaultPath"/> elsewhere.</summary>
    public static string MachineDefaultPath => OperatingSystem.IsWindows() ? WindowsDefaultPath : DefaultPath;

    private static readonly string[] Keys = ["schema", "platform", "folders", "watch_seconds", "runtime", "releases", "network", "egress", "master_key", "trusted_release_commits", "services", "state", "vault", SignerKey, "prefix", ConsoleKey, FrontKey, ChannelKey];
    private static readonly string[] ConsoleKeys = ["address", "suite_root", "machine"];

    /// <summary>The section that names a console on another machine (<see cref="HostConsole"/>).</summary>
    public const string ConsoleKey = "console";

    /// <summary>The section that names the keeper's channel the host's container serves in the VM keeper's VM (<see cref="HostChannel"/>).</summary>
    public const string ChannelKey = "channel";
    private static readonly string[] ChannelKeys = ["listen", "from"];

    /// <summary>The section that names the Windows front's names and certificates (<see cref="HostFrontName"/>).</summary>
    public const string FrontKey = "front";
    private static readonly string[] FrontNameKeys = ["name", "certificate"];
    private static readonly string[] ServiceKeys = ["image", "publish", ServerGroup.SettingsKey];
    private static readonly string[] StateKeys = ["engine", "connection", "image"];
    private static readonly string[] VaultKeys = ["image", BackupDirectoryKey];

    /// <summary>The key of a section that names the folder of the machine the host keeps copies in (<c>signer</c>, <c>vault</c>).</summary>
    public const string BackupDirectoryKey = "backup_directory";

    /// <summary>The section of the signer's copies: <c>signer: { backup_directory: /backup/signer }</c>.</summary>
    public const string SignerKey = "signer";
    private static readonly string[] SignerKeys = [BackupDirectoryKey, TrustDomainKey];

    /// <summary>The key of the signer's section that names the suite's trust domain: <c>signer: { trust_domain: suite.example.com }</c>.</summary>
    public const string TrustDomainKey = "trust_domain";

    // the keys of a connection string that name a login or its password, in the spellings SqlClient and Npgsql take
    private static readonly string[] LoginKeys = ["user id", "userid", "uid", "user", "username", "user name"];
    private static readonly string[] PasswordKeys = ["password", "pwd"];

    /// <summary>The ports each service publishes when its entry names none: the console's web address, and the Gateway's public listener (its identity home, where people sign in) and Flight SQL port.</summary>
    public static IReadOnlyList<int> DefaultPublish(SuiteService service) => HostedService.NameOf(service) switch
    {
        "console" => [7800, 7802],
        "gateway" => [7820, 7821],
        _ => [],
    };

    /// <summary>The settings in the file.</summary>
    public static HostSettings Load(string path)
    {
        var source = Describe(path);
        if (!File.Exists(path)) throw new HostSettingsException($"{source}: the host service's settings file is not there.");
        var diagnostics = new List<ConfigDiagnostic>();
        var node = StrictYamlReader.Read(File.ReadAllText(path), path, diagnostics);
        if (diagnostics.FirstOrDefault(d => d.Severity == ConfigSeverity.Error) is { } error)
            throw new HostSettingsException($"{source}: the file is not valid YAML ({error.Message}, line {error.Line}).");
        return Read(node, source);
    }

    /// <summary>
    /// The settings file at <paramref name="path"/> as a message names it: "`host.yaml` in the settings folder of the host service (`dbdatakit`) on
    /// `db-01`", or the path as the person gave it when it is outside the host's settings folder.
    /// </summary>
    public static string Describe(string path) =>
        ServicePaths.Describe(path, Path.GetDirectoryName(MachineDefaultPath)!, ServiceFolder.Settings, ServicePaths.HostService, ServicePaths.ThisMachine);

    /// <summary>Reads settings from a parsed file; <paramref name="source"/> names the file in every refusal.</summary>
    public static HostSettings Read(YamlNode? node, string source)
    {
        if (node is not YamlMapping root)
            throw new HostSettingsException($"{source}: the file must be a mapping of settings that starts with `schema: {Schema}`.");
        Known(root, Keys, source, "");
        var schema = root.Get("schema") is { } schemaNode ? Text(schemaNode, source, "schema") : null;
        if (schema != Schema)
            throw new HostSettingsException(schema is null
                ? $"{source}: `schema` is missing; the file starts with `schema: {Schema}`."
                : $"{source}: the file is `{schema}`, and this host reads `{Schema}`.");
        var platform = Optional(root, "platform", source) ?? DockerApi.DockerSocket;
        if (platform == HostSettings.VmPlatform)
        {
            // a Windows folder: the file is read on Windows, and its tests read it on any machine
            var windowsFolders = Optional(root, "folders", source) ?? WindowsDefaultFolders;
            if (!WindowsFolder().IsMatch(windowsFolders)) throw new HostSettingsException($"{source}: `folders` must be an absolute folder of this Windows machine; leave it out for the host's own settings folder.");
            return OnVm(root, source, windowsFolders);
        }
        var folders = Optional(root, "folders", source) ?? DefaultFolders;
        if (!Path.IsPathRooted(folders)) throw new HostSettingsException($"{source}: `folders` must be an absolute folder of this machine; leave it out for the host's own settings folder.");
        if (!Path.IsPathRooted(platform)) throw new HostSettingsException($"{source}: `platform` must be the absolute path of the container platform's socket on this machine, or {HostSettings.VmPlatform}; leave it out for Docker's own socket.");

        // a machine that holds only a zone's vault node runs no service
        var servicesNode = root.Get("services") as YamlMapping;
        if ((servicesNode is null || servicesNode.Entries.Count == 0) && (root.Get("vault") is null || root.Get("services") is { } given && given is not YamlMapping))
            throw new HostSettingsException($"{source}: `services` lists the services this machine runs, each with its image, like `runner: {{ image: <image>@sha256:<digest> }}`; a machine that only holds a zone's vault node names `vault:` and no service.");
        var services = new List<HostedService>();
        foreach (var entry in servicesNode?.Entries ?? [])
        {
            var name = entry.Key.Value;
            var service = HostedService.Find(name)
                ?? throw new HostSettingsException($"{source}: `services.{name}` (line {entry.Key.Line}) is not a service; the host runs {string.Join(", ", SuiteServices.All.Select(HostedService.NameOf))}.");
            if (entry.Value is not YamlMapping settings)
                throw new HostSettingsException($"{source}: `services.{name}` (line {entry.Value.Line}) must be a mapping, like `image: <image>@sha256:<digest>`.");
            Known(settings, ServiceKeys, source, $"services.{name}.");
            var imageNode = settings.Get("image")
                ?? throw new HostSettingsException($"{source}: `services.{name}.image` is missing; name the service's image pinned by its digest, like `<image>@sha256:<digest>`.");
            var image = Text(imageNode, source, $"services.{name}.image");
            if (!PinnedImage().IsMatch(image))
                throw new HostSettingsException($"{source}: `services.{name}.image` (line {imageNode.Line}) is '{image}', which is not pinned; name it by its digest, " +
                    "like `<image>@sha256:<digest>`, or an image built on this machine by its id (`docker image inspect --format '{{.Id}}' <image>`).");
            services.Add(new HostedService(service, image, Publish(settings, service, source, name, root.Get(ConsoleKey) is not null)) { Group = Group(settings, service, source, name) });
        }
        var watch = root.Get("watch_seconds") is { } watchNode ? Whole(watchNode, source, "watch_seconds", 1, 3600) : 5;
        string? runtime = null;
        if (root.Get("runtime") is { } runtimeNode)
        {
            runtime = Text(runtimeNode, source, "runtime");
            if (!PinnedImage().IsMatch(runtime))
                throw new HostSettingsException($"{source}: `runtime` (line {runtimeNode.Line}) is '{runtime}', which is not pinned; name the runtime image of sandboxed runs by its digest, " +
                    "like `<image>@sha256:<digest>`, or an image built on this machine by its id (`docker image inspect --format '{{.Id}}' <image>`).");
        }
        var releases = HostReleaseSource.DefaultBase;
        if (root.Get("releases") is { } releasesNode)
        {
            releases = Text(releasesNode, source, "releases");
            if (HostReleaseSource.Problem(releases) is { } wrong)
                throw new HostSettingsException($"{source}: `releases` (line {releasesNode.Line}) is '{releases}', which {wrong}.");
        }
        var network = HostNetwork.Relay;
        if (root.Get("network") is { } networkNode)
        {
            var word = Text(networkNode, source, "network");
            network = HostNetworks.Find(word)
                ?? throw new HostSettingsException($"{source}: `network` (line {networkNode.Line}) is '{word}'; it is {HostNetworks.Relay} or {HostNetworks.Gateway}.");
        }
        string? egress = null;
        if (root.Get("egress") is { } egressNode)
        {
            egress = Text(egressNode, source, "egress");
            if (!PinnedImage().IsMatch(egress))
                throw new HostSettingsException($"{source}: `egress` (line {egressNode.Line}) is '{egress}', which is not pinned; name the egress sidecar's image by its digest, " +
                    "like `<image>@sha256:<digest>`, or an image built on this machine by its id (`docker image inspect --format '{{.Id}}' <image>`).");
        }
        var masterKey = HostKeyProtection.File;
        if (root.Get("master_key") is { } masterKeyNode)
        {
            var word = Text(masterKeyNode, source, "master_key");
            masterKey = HostKeyProtections.Find(word)
                ?? throw new HostSettingsException($"{source}: `master_key` (line {masterKeyNode.Line}) is '{word}'; it is {HostKeyProtections.File} or {HostKeyProtections.Tpm}.");
        }
        var prefix = HostSettings.DefaultPrefix;
        if (root.Get("prefix") is { } prefixNode)
        {
            prefix = Text(prefixNode, source, "prefix");
            if (!PrefixPattern().IsMatch(prefix))
                throw new HostSettingsException($"{source}: `prefix` (line {prefixNode.Line}) is '{prefix}'; it is 1 to 24 lower-case letters and digits that start with a letter, like {HostSettings.DefaultPrefix}.");
        }
        var console = Console(root, source);
        if (console is not null)
        {
            if (servicesNode?.GetEntry("console") is { } local)
                throw new HostSettingsException($"{source}: `{ConsoleKey}` names the console at {console.Address.GetLeftPart(UriPartial.Authority)} and `services.console` (line {local.Key.Line}) runs a console on this machine; " +
                    "the services join one console. Remove `services.console`, or remove the `console:` section to join the console of this machine.");
            // the console calls each service back at its management listener, so a list of ports that leaves it out is refused
            foreach (var service in services.Where(s => !s.Publish.Contains(HostedService.ManagementPort(s.Service))))
                throw new HostSettingsException($"{source}: `services.{service.Name}.publish` names {string.Join(", ", service.Publish)}, and the console at {console.Address.GetLeftPart(UriPartial.Authority)} " +
                    $"calls the {service.Name} at port {HostedService.ManagementPort(service.Service)}; add {HostedService.ManagementPort(service.Service)} to the list, or remove the line.");
        }
        if (network == HostNetwork.Gateway && egress is null)
            throw new HostSettingsException($"{source}: `network` is {HostNetworks.Gateway}, which needs `egress`, the image of the egress sidecar, pinned by its digest like `<image>@sha256:<digest>`.");
        var vault = Vault(root, source);
        return new HostSettings(platform, folders, [.. services.OrderBy(s => s.Service.StartOrder)])
        {
            WatchSeconds = watch, Runtime = runtime, Releases = releases, State = State(root, source), VaultImage = vault.Image, VaultBackupDirectory = vault.BackupDirectory, Signer = Signer(root, source), Network = network, Egress = egress, MasterKey = masterKey,
            TrustedReleaseCommits = TrustedCommits(root, source), Prefix = prefix, Console = console, Front = Front(root, source), Channel = Channel(root, source),
        };
    }

    // the channel: section, the keeper's channel the host's container serves in the keeper's VM
    private static HostChannel? Channel(YamlMapping root, string source)
    {
        if (root.Get(ChannelKey) is not { } node) return null;
        if (node is not YamlMapping section)
            throw new HostSettingsException($"{source}: `{ChannelKey}` (line {node.Line}) must be a mapping, like `{ChannelKey}: {{ listen: {HostChannel.Vsock} }}` or `{{ listen: {HostChannel.Tcp}, from: 10.78.70.1 }}`.");
        Known(section, ChannelKeys, source, ChannelKey + ".");
        var listen = section.Get("listen") is { } listenNode ? Text(listenNode, source, $"{ChannelKey}.listen")
            : throw new HostSettingsException($"{source}: `{ChannelKey}.listen` is missing; it is {HostChannel.Vsock} or {HostChannel.Tcp}.");
        var fromNode = section.Get("from");
        if (listen == HostChannel.Vsock)
        {
            if (fromNode is not null)
                throw new HostSettingsException($"{source}: `{ChannelKey}.from` (line {fromNode.Line}) names the keeper's address of a TCP channel, and `{ChannelKey}.listen` is {HostChannel.Vsock}.");
            return new HostChannel(null);
        }
        if (listen != HostChannel.Tcp)
            throw new HostSettingsException($"{source}: `{ChannelKey}.listen` (line {section.Get("listen")!.Line}) is '{listen}'; it is {HostChannel.Vsock} or {HostChannel.Tcp}.");
        var from = fromNode is null
            ? throw new HostSettingsException($"{source}: `{ChannelKey}.from` is missing; a TCP channel takes connections from the keeper's address alone, like `from: 10.78.70.1`.")
            : Text(fromNode, source, $"{ChannelKey}.from");
        if (!System.Net.IPAddress.TryParse(from, out var address) || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            throw new HostSettingsException($"{source}: `{ChannelKey}.from` (line {fromNode.Line}) is '{from}', which is not an IPv4 address.");
        return new HostChannel(address);
    }

    /// <summary>
    /// Writes the section <c>console:</c> naming <paramref name="console"/> at the end of the settings file <paramref name="path"/>, keeping every other
    /// line and the file's mode, through a file beside it so the settings are never half written. A file that names the same console already is left
    /// as it is; one that names another console, or runs a console itself, is refused naming the lines, since the services join one console.
    /// </summary>
    public static void WriteConsole(string path, HostConsole console)
    {
        var settings = Load(path);
        var address = console.Address.GetLeftPart(UriPartial.Authority);
        if (settings.Services.Any(s => s.Service == SuiteServices.Console))
            throw new HostSettingsException($"{path}: `services.console` runs a console on this machine, and its services join it with no command. Remove `services.console` to join the console at {address} instead.");
        if (settings.Console is { } named)
        {
            if (named.Address.GetLeftPart(UriPartial.Authority) == address && named.SuiteRoot == console.SuiteRoot && named.Machine == console.Machine) return;
            throw new HostSettingsException($"{path}: the `{ConsoleKey}:` section names the console at {named.Address.GetLeftPart(UriPartial.Authority)} (root {Thumbprints.Format(named.SuiteRoot)}, this machine as {named.Machine}), " +
                $"not {address} (root {Thumbprints.Format(console.SuiteRoot)}, this machine as {console.Machine}). The services join one console: to join another, forget this machine on the first console " +
                $"(`dbdatakit-console host forget {named.Machine}`), remove the `{ConsoleKey}:` section, and run the command again.");
        }
        var text = File.ReadAllText(path);
        Replace(path, text + ConsoleSection(text, console));
    }

    /// <summary>
    /// Whether <c>dbdatakit join</c> writes the settings' <c>services:</c> from the services the machine's token names: the settings list every service
    /// of the suite, as the install writes them, name no console on another machine, and the host has started none of them (no service has its host
    /// folder). A machine whose console has run keeps its settings, and the join refuses them.
    /// Design: docs/host-service.md#joining-a-console-on-another-machine
    /// </summary>
    public static bool TakesServicesFromToken(HostSettings settings) =>
        settings.Console is null
        && SuiteServices.All.All(service => settings.Services.Any(s => s.Service == service))
        && !settings.Services.Any(s => Directory.Exists(ServiceHost.HostFolderOf(settings, s)));

    /// <summary>
    /// Writes <c>services:</c> as <paramref name="grants"/> name them, and the section <c>console:</c> naming <paramref name="console"/>, in one write
    /// that keeps every other line and the file's mode (<see cref="TakesServicesFromToken"/>). Each service keeps its <c>image</c> and its
    /// <c>publish</c> line, and a Runner gets the group the token names. A token that names no service leaves no <c>services:</c> line. A file the
    /// host would refuse is not written.
    /// </summary>
    public static void WriteJoin(string path, HostConsole console, IReadOnlyList<HostGrant> grants)
    {
        var text = JoinedText(path, console, grants);
        Replace(path, text);
    }

    /// <summary>
    /// The refusal <see cref="WriteJoin"/> would give whatever services the token names, checked before the token is spent: the settings written with
    /// every service a token can name must be ones the host reads.
    /// </summary>
    public static void CheckJoin(string path, HostConsole console) =>
        JoinedText(path, console, [.. SuiteServices.All.Where(s => s != SuiteServices.Console).Select(s => new HostGrant(HostedService.NameOf(s), null, []))]);

    private static string JoinedText(string path, HostConsole console, IReadOnlyList<HostGrant> grants)
    {
        var diagnostics = new List<ConfigDiagnostic>();
        var written = File.ReadAllText(path);
        if (StrictYamlReader.Read(written, path, diagnostics) is not YamlMapping root || root.GetEntry("services") is not { } services || services.Value is not YamlMapping entries)
            throw new HostSettingsException($"{path}: `services` is not a mapping of the machine's services, so it cannot be written from the token.");
        var settings = Load(path);

        var block = new StringBuilder();
        foreach (var service in SuiteServices.All)
        {
            var name = HostedService.NameOf(service);
            if (grants.FirstOrDefault(g => g.Service == name) is not { } grant || settings.Services.FirstOrDefault(s => s.Service == service) is not { } kept) continue;
            block.Append("  ").Append(name).Append(":\n    image: ").Append(kept.Image).Append('\n');
            if (entries.Get(name) is YamlMapping entry && entry.Get("publish") is not null)
                block.Append("    publish: [").Append(string.Join(", ", kept.Publish)).Append("]\n");
            if (service == SuiteServices.Runner && grant.Group is { } group) block.Append("    ").Append(ServerGroup.SettingsKey).Append(": ").Append(group).Append('\n');
        }

        // the section runs from its key to the line before the next top-level key, without the comments and blank lines that lead that key
        var lines = written.Split('\n').ToList();
        var start = services.Key.Line - 1;
        var end = root.Entries.Select(e => e.Key.Line - 1).Where(line => line > start).DefaultIfEmpty(lines.Count).Min();
        while (end > start + 1 && (lines[end - 1].Trim().Length == 0 || lines[end - 1].StartsWith('#'))) end--;
        lines.RemoveRange(start, end - start);
        if (block.Length > 0) lines.InsertRange(start, ("services:\n" + block.ToString().TrimEnd('\n')).Split('\n'));
        var text = string.Join('\n', lines);
        if (!text.EndsWith('\n')) text += "\n";
        text += ConsoleSection(text, console);
        Read(StrictYamlReader.Read(text, path, diagnostics), Describe(path));
        return text;
    }

    private static string ConsoleSection(string before, HostConsole console) =>
        $"{(before.Length == 0 || before.EndsWith('\n') ? "" : "\n")}{ConsoleKey}:                                # written by `dbdatakit join`\n" +
        $"  address: {console.Address.GetLeftPart(UriPartial.Authority)}\n  suite_root: {Thumbprints.Format(console.SuiteRoot)}\n  machine: {console.Machine}\n";

    // through a file beside it, keeping the file's mode, so the settings are never half written
    private static void Replace(string path, string text)
    {
        var temporary = path + ".new";
        File.WriteAllText(temporary, text);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, File.GetUnixFileMode(path));
        File.Move(temporary, path, overwrite: true);
    }

    // the console: section, a console on another machine that `dbdatakit join` names
    private static HostConsole? Console(YamlMapping root, string source)
    {
        if (root.Get(ConsoleKey) is not { } node) return null;
        if (node is not YamlMapping section)
            throw new HostSettingsException($"{source}: `{ConsoleKey}` (line {node.Line}) must be a mapping of address, suite_root and machine, as `dbdatakit join` writes it.");
        // the console's own certificate was pinned before the suite had a root: such a section cannot be used, and says how to join again
        if (section.Get("thumbprint") is { } old)
            throw new HostSettingsException($"{source}: `{ConsoleKey}.thumbprint` (line {old.Line}) pins the console's own certificate, which this release no longer does: the console's " +
                $"command names the suite's root now (`suite_root`). Forget this machine on the console, remove the `{ConsoleKey}:` section, and run the console's new `dbdatakit join` command.");
        Known(section, ConsoleKeys, source, ConsoleKey + ".");
        string Required(string key) => section.Get(key) is { } value ? Text(value, source, $"{ConsoleKey}.{key}")
            : throw new HostSettingsException($"{source}: `{ConsoleKey}.{key}` is missing; run `dbdatakit join` again with the command the console printed, or remove the `{ConsoleKey}:` section.");
        var address = Required("address");
        if (JoinAddresses.Problem(address) is { } wrong)
            throw new HostSettingsException($"{source}: `{ConsoleKey}.address` (line {section.Get("address")!.Line}) is '{address}': {wrong}.");
        var thumbprint = Thumbprints.Parse(Required("suite_root"))
            ?? throw new HostSettingsException($"{source}: `{ConsoleKey}.suite_root` (line {section.Get("suite_root")!.Line}) is not sha256: and 64 hex digits, as the console's command prints it.");
        var machine = Required("machine");
        if (Uri.CheckHostName(machine) is UriHostNameType.Unknown or UriHostNameType.Basic)
            throw new HostSettingsException($"{source}: `{ConsoleKey}.machine` (line {section.Get("machine")!.Line}) is '{machine}', which is not a host name or an address.");
        return new HostConsole(new Uri(new Uri(address).GetLeftPart(UriPartial.Authority)), thumbprint, machine);
    }

    // the keys a Windows host whose services run in the VM keeper's VM takes: the host inside reads the services, the state and the rest from its own file
    private static readonly string[] VmKeys = ["schema", "platform", "folders", "watch_seconds", FrontKey];

    [GeneratedRegex(@"^[A-Za-z]:\\[^:*?""<>|]*$")]
    private static partial Regex WindowsFolder();

    private static HostSettings OnVm(YamlMapping root, string source, string folders)
    {
        foreach (var entry in root.Entries.Where(e => !VmKeys.Contains(e.Key.Value, StringComparer.Ordinal)))
            throw new HostSettingsException($"{source}: `{entry.Key.Value}` (line {entry.Key.Line}) is a setting of the host in the VM, and `platform` is {HostSettings.VmPlatform}: " +
                $"the host in the VM reads it from its own host.yaml (the file given to `dbdatakit vm create --host-settings`). Here the host takes {string.Join(", ", VmKeys)}.");
        var watch = root.Get("watch_seconds") is { } watchNode ? Whole(watchNode, source, "watch_seconds", 1, 3600) : 5;
        return new HostSettings(HostSettings.VmPlatform, folders, []) { WatchSeconds = watch, Front = Front(root, source) };
    }

    // the front: section, a list of names with the certificate each is served with
    private static List<HostFrontName> Front(YamlMapping root, string source)
    {
        if (root.Get(FrontKey) is not { } node) return [];
        if (node is not YamlSequence { Items.Count: > 0 } list)
            throw new HostSettingsException($"{source}: `{FrontKey}` (line {node.Line}) must be a list of the names the front answers on, like `- {{ name: suite.example.com, certificate: CN=suite.example.com }}`.");
        var names = new List<HostFrontName>();
        foreach (var item in list.Items)
        {
            if (item is not YamlMapping entry)
                throw new HostSettingsException($"{source}: `{FrontKey}` (line {item.Line}) lists mappings of name and certificate, like `- {{ name: suite.example.com, certificate: CN=suite.example.com }}`.");
            Known(entry, FrontNameKeys, source, FrontKey + ".");
            string Required(string key) => entry.Get(key) is { } value ? Text(value, source, $"{FrontKey}.{key}")
                : throw new HostSettingsException($"{source}: `{FrontKey}.{key}` is missing in the entry at line {item.Line}; each name the front answers on has its certificate.");
            var name = Required("name");
            if (Uri.CheckHostName(name) != UriHostNameType.Dns)
                throw new HostSettingsException($"{source}: `{FrontKey}.name` (line {entry.Get("name")!.Line}) is '{name}', which is not a DNS name; clients reach the front by name, and the certificate is chosen by it.");
            var certificate = Required("certificate");
            if (!CertificateName().IsMatch(certificate))
                throw new HostSettingsException($"{source}: `{FrontKey}.certificate` (line {entry.Get("certificate")!.Line}) is '{certificate}'; name the certificate of the machine's store by its thumbprint " +
                    "(40 hex digits) or its subject (CN=...).");
            if (names.FirstOrDefault(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)) is not null)
                throw new HostSettingsException($"{source}: `{FrontKey}` names {name} twice (line {entry.Get("name")!.Line}).");
            names.Add(new HostFrontName(name.ToLowerInvariant(), certificate));
        }
        return names;
    }

    // the state: section: the engine and a connection to the server and the database. A password is never written in this file, and each service
    // connects with its own login, so a connection that names either is refused
    private static HostStateDatabase? State(YamlMapping root, string source)
    {
        if (root.Get("state") is not { } node) return null;
        if (node is not YamlMapping state)
            throw new HostSettingsException($"{source}: `state` (line {node.Line}) must be a mapping, like `state: {{ engine: postgres, connection: \"Host=db;Database=dbdatakit\" }}`.");
        Known(state, StateKeys, source, "state.");
        var engineNode = state.Get("engine") ?? throw new HostSettingsException($"{source}: `state.engine` is missing; it is postgres or sqlserver.");
        var engine = Text(engineNode, source, "state.engine");
        if (EngineNames.TryAlias(engine, out var name) && name is EngineNames.Postgres or EngineNames.SqlServer)
            throw new HostSettingsException($"{source}: `state.engine` (line {engineNode.Line}) is '{engine}', which the host's settings do not take; write '{name}'.");
        if (engine is not (EngineNames.Postgres or EngineNames.SqlServer))
            throw new HostSettingsException($"{source}: `state.engine` (line {engineNode.Line}) is '{engine}'; the services' state is on {EngineNames.Postgres} or {EngineNames.SqlServer}.");
        if (state.Get("image") is { } imageNode)
        {
            // the host starts the state database itself: the services reach it at its container's name, so the file names no connection
            if (state.Get("connection") is { } both)
                throw new HostSettingsException($"{source}: `state.connection` (line {both.Line}) and `state.image` (line {imageNode.Line}) are both given; name an external server " +
                    "with `connection`, or the image of a state container the host starts with `image`, not both.");
            if (engine != EngineNames.Postgres)
                throw new HostSettingsException($"{source}: `state.image` (line {imageNode.Line}) starts a state container, which the host runs for postgres only; name an external " +
                    "SQL Server with `state.connection` instead.");
            var image = Text(imageNode, source, "state.image");
            if (!PinnedImage().IsMatch(image))
                throw new HostSettingsException($"{source}: `state.image` (line {imageNode.Line}) is '{image}', which is not pinned; name it by its digest, " +
                    "like `postgres@sha256:<digest>`, or an image on this machine by its id (`docker image inspect --format '{{.Id}}' <image>`).");
            return new HostStateDatabase(engine, HostStateDatabase.ContainerConnection) { Image = image };
        }
        var connectionNode = state.Get("connection")
            ?? throw new HostSettingsException($"{source}: `state.connection` is missing; it names the server and the database, like \"Host=db.example.com;Port=5432;Database=dbdatakit\", " +
                "or `state.image` names the image of a PostgreSQL container the host starts.");
        var connection = Text(connectionNode, source, "state.connection");
        var builder = new System.Data.Common.DbConnectionStringBuilder();
        try
        {
            builder.ConnectionString = connection;
        }
        catch (ArgumentException e)
        {
            throw new HostSettingsException($"{source}: `state.connection` (line {connectionNode.Line}) is not a connection string ({e.Message}).", e);
        }
        var keys = builder.Keys.Cast<string>().Select(k => k.Trim().ToLowerInvariant()).ToList();
        if (keys.FirstOrDefault(k => PasswordKeys.Contains(k)) is { } password)
            throw new HostSettingsException($"{source}: `state.connection` (line {connectionNode.Line}) has a password in it ({password}=...), and a password is never written " +
                "in the host's settings. Remove it: each service reads its login's password from its own secret store, as the secret dbdatakit:server:state:host.");
        if (keys.FirstOrDefault(k => LoginKeys.Contains(k)) is { } login)
            throw new HostSettingsException($"{source}: `state.connection` (line {connectionNode.Line}) names a login ({login}=...). Remove it: each service connects " +
                "with a login of its own, dbdatakit_<service> or dbdatakit_<service>_<group>, which it adds itself.");
        return new HostStateDatabase(engine, connection);
    }

    // the commits whose releases the machine trusts from any ref: a list of full commit ids
    // the signer: section: the folder the host keeps a sealed copy of the signer's records in each day, an absolute folder of the machine, and the
    // suite's trust domain, which the signer writes into the root it makes at its first start
    private static HostSignerSettings? Signer(YamlMapping root, string source)
    {
        if (root.Get(SignerKey) is not { } node) return null;
        if (node is not YamlMapping signer)
            throw new HostSettingsException($"{source}: `signer` (line {node.Line}) must be a mapping, like `signer: {{ backup_directory: /backup/signer }}`.");
        Known(signer, SignerKeys, source, "signer.");
        var folderNode = signer.Get(BackupDirectoryKey);
        var domainNode = signer.Get(TrustDomainKey);
        if (folderNode is null && domainNode is null)
            throw new HostSettingsException($"{source}: `signer` (line {node.Line}) names neither `{BackupDirectoryKey}`, the folder the host keeps the copies of the signer's records in, nor `{TrustDomainKey}`, the suite's trust domain.");
        string? domain = null;
        if (domainNode is not null)
        {
            domain = Text(domainNode, source, $"signer.{TrustDomainKey}");
            if (DbDataKit.Trust.SuiteTrustDomain.Problem(domain) is { } problem)
                throw new HostSettingsException($"{source}: `signer.{TrustDomainKey}` (line {domainNode.Line}): {problem}.");
        }
        return new HostSignerSettings(folderNode is null ? null : BackupFolder(folderNode, source, $"signer.{BackupDirectoryKey}", "/backup/signer"), domain);
    }

    // an absolute folder of the machine, as a Linux path whichever system reads the file: the host that copies runs on Linux
    private static string BackupFolder(YamlNode folderNode, string source, string key, string example)
    {
        var folder = Text(folderNode, source, key);
        if (!folder.StartsWith('/') || folder.Contains('\0') || folder.TrimEnd('/').Length == 0 || folder.Split('/').Any(part => part is ".." or "."))
            throw new HostSettingsException(
                $"{source}: `{key}` (line {folderNode.Line}) is '{folder}'; name an absolute folder of the machine, like {example}, with no '..' in it.");
        return folder.TrimEnd('/');

    }

    // the vault: section: the OpenBao image the host runs a zone's node from. Which zone, the node's name and its peers come from the trust policy's
    // zones (HostVaultPlace), so a key of the earlier section (zone, node, address, peers, voter) is refused as unknown, naming it
    private static (string? Image, string? BackupDirectory) Vault(YamlMapping root, string source)
    {
        if (root.Get("vault") is not { } node) return (null, null);
        if (node is not YamlMapping vault)
            throw new HostSettingsException($"{source}: `vault` (line {node.Line}) must be a mapping, like `vault: {{ image: <image>@sha256:<digest> }}`.");
        Known(vault, VaultKeys, source, "vault.");
        if (vault.Get("image") is not { } imageNode)
            throw new HostSettingsException($"{source}: `vault.image` is missing (line {node.Line}); it is the OpenBao image of the release, pinned by its digest.");
        var image = Text(imageNode, source, "vault.image");
        if (!PinnedImage().IsMatch(image))
            throw new HostSettingsException($"{source}: `vault.image` is '{image}', which is not pinned; name it by its digest, like `quay.io/openbao/openbao@sha256:<digest>`.");
        return (image, vault.Get(BackupDirectoryKey) is { } folderNode ? BackupFolder(folderNode, source, $"vault.{BackupDirectoryKey}", "/backup/vault") : null);
    }

    private static List<string> TrustedCommits(YamlMapping root, string source)
    {
        if (root.Get("trusted_release_commits") is not { } node) return [];
        var items = node is YamlSequence sequence ? sequence.Items : [node];
        var commits = new List<string>();
        foreach (var item in items)
        {
            var commit = Text(item, source, "trusted_release_commits");
            if (!ReleaseAttestation.IsCommit(commit))
                throw new HostSettingsException($"{source}: `trusted_release_commits` (line {item.Line}) names '{commit}', which is not a full commit id (40 hex digits).");
            commits.Add(commit.ToLowerInvariant());
        }
        return [.. commits.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The ports a service publishes when its entry names none and its console is on another machine (<paramref name="remoteConsole"/>): the ports
    /// of <see cref="DefaultPublish(SuiteService)"/> and the listener the console calls it at.
    /// </summary>
    public static IReadOnlyList<int> DefaultPublish(SuiteService service, bool remoteConsole) =>
        remoteConsole && !DefaultPublish(service).Contains(HostedService.ManagementPort(service)) ? [.. DefaultPublish(service), HostedService.ManagementPort(service)] : DefaultPublish(service);

    private static List<int> Publish(YamlMapping settings, SuiteService service, string source, string name, bool remoteConsole)
    {
        if (settings.Get("publish") is not { } node) return [.. DefaultPublish(service, remoteConsole)];
        var items = node is YamlSequence sequence ? sequence.Items : [node];
        var ports = new List<int>();
        var block = service.Ports;
        foreach (var item in items)
        {
            var port = Whole(item, source, $"services.{name}.publish", 1, 65535);
            if (port < block.Start || port > block.End)
                throw new HostSettingsException($"{source}: `services.{name}.publish` (line {item.Line}) names {port}, outside the {name}'s ports {block.Start} to {block.End}.");
            if (ports.Contains(port))
                throw new HostSettingsException($"{source}: `services.{name}.publish` (line {item.Line}) names {port} twice.");
            ports.Add(port);
        }
        return ports;
    }

    // the group of a service of a group, which the host writes into its server.yaml; only a Runner takes one, and a Runner without the key is in main
    private static string? Group(YamlMapping settings, SuiteService service, string source, string name)
    {
        var node = settings.Get(ServerGroup.SettingsKey);
        if (service != SuiteServices.Runner)
            return node is null ? null : throw new HostSettingsException($"{source}: `services.{name}.{ServerGroup.SettingsKey}` (line {node.Line}): the host gives a group to the runner only; remove the line.");
        if (node is null) return ServerGroup.Default;
        var group = Text(node, source, $"services.{name}.{ServerGroup.SettingsKey}");
        if (ServerGroup.Problem(group) is { } problem)
            throw new HostSettingsException($"{source}: `services.{name}.{ServerGroup.SettingsKey}` (line {node.Line}): {problem}.");
        return group;
    }

    private static void Known(YamlMapping mapping, string[] keys, string source, string prefix)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in mapping.Entries)
        {
            if (!keys.Contains(entry.Key.Value, StringComparer.Ordinal) && prefix != "services.")
                throw new HostSettingsException($"{source}: `{prefix}{entry.Key.Value}` (line {entry.Key.Line}) is not a setting of the host service; it takes {string.Join(", ", keys.Select(k => prefix + k))}.");
            if (!seen.Add(entry.Key.Value))
                throw new HostSettingsException($"{source}: `{prefix}{entry.Key.Value}` (line {entry.Key.Line}) is given twice.");
        }
    }

    private static string Text(YamlNode node, string source, string key) =>
        node is YamlScalar { Value.Length: > 0 } scalar ? scalar.Value : throw new HostSettingsException($"{source}: `{key}` (line {node.Line}) must be text.");

    private static string? Optional(YamlMapping mapping, string key, string source) => mapping.Get(key) is { } node ? Text(node, source, key) : null;

    private static int Whole(YamlNode node, string source, string key, int min, int max)
    {
        var text = Text(node, source, key);
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= min && value <= max
            ? value
            : throw new HostSettingsException($"{source}: `{key}` (line {node.Line}) must be a whole number from {min} to {max}, not '{text}'.");
    }

    // a certificate of the machine's store: its thumbprint, or its subject
    [GeneratedRegex("^([0-9A-Fa-f]{40}|CN=.+)$")]
    private static partial Regex CertificateName();

    [GeneratedRegex("^[a-z][a-z0-9]{0,23}$")]
    private static partial Regex PrefixPattern();

    // <name>@sha256:<64 hex>, or sha256:<64 hex> (the id of an image on this machine)
    [GeneratedRegex("^([a-z0-9][a-z0-9._/:-]*@)?sha256:[0-9a-f]{64}$")]
    private static partial Regex PinnedImage();
}

/// <summary>The host's settings file is missing or holds a value the host does not take; the message names the file and the key.</summary>
public sealed class HostSettingsException(string message, Exception? inner = null) : InvalidOperationException(message, inner);
