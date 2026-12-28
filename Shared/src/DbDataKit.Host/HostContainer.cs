using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace DbDataKit.Host;

/// <summary>
/// The host service's own container, when the host runs from its image: the definition the host makes from its settings, so an install is one
/// <c>docker run</c> of the image that creates it, and a handover creates the next one the same way. The container holds what the host needs and
/// nothing else of the machine: the platform's socket, the host's folders at the same path inside and out (the host hands those paths to the platform
/// for the services' mounts), the folder of its settings when it is elsewhere, the keeper's folder in the keeper's VM, and the TPM's device when the
/// master key is sealed to it. The platform's restart policy keeps it running, so no unit of the machine starts it.
/// Design: docs/host-service.md#the-host-in-its-own-image
/// </summary>
/// <param name="Name">The container's name: the host's prefix, or the prefix and <see cref="NextSuffix"/> for the host a handover starts.</param>
/// <param name="Image">The host image, as the platform names it (by its id or digest, or a name on this machine).</param>
/// <param name="Prefix">The host's prefix (<see cref="HostSettings.Prefix"/>), the value of its label <see cref="SelfLabel"/>.</param>
/// <param name="Platform">The platform's socket, mounted at the same path.</param>
/// <param name="Folders">The host's folders (<see cref="HostSettings.Folders"/>), mounted at the same path.</param>
/// <param name="SettingsPath">The host's settings file, which <c>serve</c> in the container reads.</param>
public sealed record HostContainerSpec(string Name, string Image, string Prefix, string Platform, string Folders, string SettingsPath)
{
    /// <summary>The program in the host image.</summary>
    public const string ProgramPath = "/opt/dbdatakit/dbdatakit";

    /// <summary>The label that marks the host's own container; its value is the host's prefix. The services' label is another, so the host never takes its own container for a stale service.</summary>
    public const string SelfLabel = "dbdatakit.host.self";

    /// <summary>The variable that tells the program it runs as the host in its own container, and the container's name.</summary>
    public const string ContainerVariable = "DBDATAKIT_HOST_CONTAINER";

    /// <summary>The end of the name of the host a handover starts beside the running one; the two names alternate from one handover to the next.</summary>
    public const string NextSuffix = "-next";

    /// <summary>
    /// The security option every host container has on a machine that enforces SELinux: the platform's socket is labelled for the platform alone, and
    /// the host writes the services' folders, which the platform labels for each service's container, so the host runs unconfined (<c>spc_t</c>),
    /// as the systemd unit's host does. It already holds the socket, which is root on the machine.
    /// </summary>
    public const string SelinuxOption = "label=disable";

    /// <summary>
    /// The security option of a host that listens on the keeper's vsock channel: the platform's default seccomp profile refuses a socket of the
    /// vsock family.
    /// </summary>
    public const string VsockOption = "seccomp=unconfined";

    /// <summary>Whether the master key is sealed to the TPM, so the container gets the TPM's resource manager (<see cref="HostInstall.TpmDevice"/>).</summary>
    public bool Tpm { get; init; }

    /// <summary>The keeper's channel the host serves in the keeper's VM, or null.</summary>
    public HostChannel? Channel { get; init; }

    /// <summary>The folder the host keeps the copies of the signer's records in (<see cref="HostSignerSettings.BackupDirectory"/>), or null.</summary>
    public string? SignerCopies { get; init; }

    /// <summary>The folder the host keeps the snapshots of its zone's OpenBao cluster in (<see cref="HostSettings.VaultBackupDirectory"/>), or null.</summary>
    public string? VaultSnapshots { get; init; }

    /// <summary>The definition of the host's container named <paramref name="name"/> on <paramref name="image"/>, from the settings.</summary>
    public static HostContainerSpec For(HostSettings settings, string settingsPath, string name, string image) =>
        new(name, image, settings.Prefix, settings.Platform, settings.Folders, Path.GetFullPath(settingsPath))
        {
            Tpm = settings.MasterKey == HostKeyProtection.Tpm,
            Channel = settings.Channel,
            SignerCopies = settings.Signer?.BackupDirectory,
            VaultSnapshots = settings.VaultBackupDirectory,
        };

    /// <summary>The name of the host's container on a machine whose host has the prefix <paramref name="prefix"/>.</summary>
    public static string FirstName(string prefix) => prefix;

    /// <summary>The name a handover gives the next host: the other of the two names.</summary>
    public static string OtherName(string prefix, string current) => current == FirstName(prefix) ? prefix + NextSuffix : FirstName(prefix);

    /// <summary>
    /// The folders mounted from the machine, each at the same path: the socket, the host's folders, the settings' folder when it is elsewhere, the
    /// keeper's folder, and the folders of the signer's copies and of the vault's snapshots when they are elsewhere.
    /// </summary>
    public IReadOnlyList<string> Binds
    {
        get
        {
            var binds = new List<string> { $"{Platform}:{Platform}", $"{Folders}:{Folders}" };
            var settingsFolder = Path.GetDirectoryName(SettingsPath)!;
            if (!IsWithin(settingsFolder, Folders)) binds.Add($"{settingsFolder}:{settingsFolder}");
            if (Channel is not null) binds.Add($"{HostChannel.KeeperFolder}:{HostChannel.KeeperFolder}:ro");
            foreach (var copies in new[] { SignerCopies, VaultSnapshots }.OfType<string>().Distinct(StringComparer.Ordinal))
                if (!IsWithin(copies, Folders) && !IsWithin(copies, settingsFolder)) binds.Add($"{copies}:{copies}");
            return binds;
        }
    }

    /// <summary>The devices of the machine the container gets: the TPM's resource manager when the master key is sealed to it.</summary>
    public IReadOnlyList<string> Devices => Tpm ? [HostInstall.TpmDevice] : [];

    /// <summary>The security options: unconfined by SELinux always, and without the default seccomp profile when the host listens on vsock.</summary>
    public IReadOnlyList<string> SecurityOptions => Channel is { OnVsock: true } ? [SelinuxOption, VsockOption] : [SelinuxOption];

    /// <summary>The command the container runs: <c>serve</c> with the settings file.</summary>
    public IReadOnlyList<string> Command => ["serve", "--settings", SettingsPath];

    /// <summary>The labels of the container.</summary>
    public IReadOnlyDictionary<string, string> Labels => new Dictionary<string, string> { [SelfLabel] = Prefix };

    /// <summary>
    /// The options of <c>docker run</c> (or <c>podman run</c>) for a one-off container of the same definition, without its name, its restart policy and
    /// its command: what the machine's <c>dbdatakit</c> command runs a command in when no host runs (<see cref="Wrapper"/>). One option or value a line.
    /// </summary>
    public IReadOnlyList<string> RunOptions
    {
        get
        {
            var options = new List<string> { "--network", "host" };
            foreach (var option in SecurityOptions) options.AddRange(["--security-opt", option]);
            foreach (var bind in Binds) options.AddRange(["--volume", bind]);
            foreach (var device in Devices) options.AddRange(["--device", device]);
            return options;
        }
    }

    /// <summary>
    /// The body of <c>POST /containers/create</c>: the image's own program running <see cref="Command"/> as root, on the machine's network (the
    /// keeper's channel listens on the VM's address), with <paramref name="restartPolicy"/>, the platform's health check that asks the host whether
    /// it is ready (<c>dbdatakit container health</c>), and its output kept by the platform as JSON lines, bounded.
    /// </summary>
    public JsonObject Body(string restartPolicy) => new()
    {
        ["Image"] = Image,
        ["Cmd"] = new JsonArray([.. Command.Select(word => (JsonNode?)word)]),
        ["Env"] = new JsonArray($"{ContainerVariable}={Name}"),
        ["Labels"] = new JsonObject(Labels.Select(l => KeyValuePair.Create(l.Key, (JsonNode?)l.Value))),
        ["Healthcheck"] = new JsonObject
        {
            ["Test"] = new JsonArray("CMD", ProgramPath, "container", "health"),
            // asked every second until the first answer that it is ready, then every 30 seconds; a start never counts as a failure
            ["Interval"] = Nanoseconds(TimeSpan.FromSeconds(30)),
            ["StartInterval"] = Nanoseconds(TimeSpan.FromSeconds(1)),
            ["StartPeriod"] = Nanoseconds(TimeSpan.FromHours(1)),
            ["Timeout"] = Nanoseconds(TimeSpan.FromSeconds(10)),
            ["Retries"] = 3,
        },
        ["HostConfig"] = new JsonObject
        {
            ["Binds"] = new JsonArray([.. Binds.Select(b => (JsonNode?)b)]),
            ["Devices"] = new JsonArray([.. Devices.Select(d => (JsonNode?)new JsonObject { ["PathOnHost"] = d, ["PathInContainer"] = d, ["CgroupPermissions"] = "rw" })]),
            ["SecurityOpt"] = new JsonArray([.. SecurityOptions.Select(o => (JsonNode?)o)]),
            ["NetworkMode"] = "host",
            ["RestartPolicy"] = new JsonObject { ["Name"] = restartPolicy },
            ["LogConfig"] = new JsonObject
            {
                ["Type"] = "json-file",
                ["Config"] = new JsonObject { ["max-size"] = "10m", ["max-file"] = "5" },
            },
        },
    };

    /// <summary>
    /// The restart policy on Docker: the container comes back after a crash and after the platform or the machine restarts, and stays stopped when an
    /// administrator stops it.
    /// </summary>
    public const string DockerRestartPolicy = "unless-stopped";

    /// <summary>
    /// The restart policy on Podman, which has no service of its own to restart containers: <c>podman-restart.service</c> starts the containers of
    /// this policy at the machine's start (and no other), and Podman treats <c>unless-stopped</c> as this one.
    /// </summary>
    public const string PodmanRestartPolicy = "always";

    /// <summary>
    /// The machine's <c>dbdatakit</c> command: a script that runs the host's command in the host's running container, and, when none runs, in a
    /// one-off container of the host image the host last ran ready, with the same mounts, so a rollback works when a new host cannot start. It reads the
    /// host's record (<see cref="HostContainerRecord"/>) in <paramref name="folders"/>; before the host's first start, when there is no record yet, it
    /// runs the image and options of <paramref name="installed"/>, which the install writes into the script, so <c>dbdatakit container install</c> and the
    /// state commands work before the host is first ready. The one-off container is told its image (<see cref="ImageVariable"/>), since a container on
    /// the machine's network cannot find itself by its host name.
    /// </summary>
    public static string Wrapper(string folders, HostContainerRecord? installed = null)
    {
        var record = HostContainerRecord.FolderIn(folders);
        var fallback = installed is null
            ? """
              echo "dbdatakit: $record does not name the host's container: the host service does not run from its image on this machine, or this account cannot read the record (run the command as root)." >&2
              exit 1
              """
            : $"""
              name={Quote(installed.Name)}
              image={Quote(installed.Image)}
              run=({string.Join(' ', installed.RunOptions.Select(Quote))})
              """;
        return """
            #!/bin/bash
            # dbdatakit: the host service's command on this machine. It runs the command in the host's running container, or, when none runs, in a
            # one-off container of the host image the host last ran ready, with the same mounts. Written by `dbdatakit container wrapper`.
            # Design: docs/host-service.md#the-command-on-the-machine
            set -euo pipefail
            record=@RECORD@
            if [[ -r $record/image && -r $record/name && -r $record/run-options ]]; then
              name=$(< "$record/name")
              image=$(< "$record/image")
              mapfile -t run < "$record/run-options"
            else
            @FALLBACK@
            fi
            # the platform as install.sh finds it: Docker when it answers, else Podman; Docker is asked only when both commands are there, since a
            # machine can keep Docker's command with Docker stopped and run the host on Podman
            engine=docker
            if ! command -v docker > /dev/null 2>&1 || { command -v podman > /dev/null 2>&1 && ! docker info > /dev/null 2>&1; }; then engine=podman; fi
            options=(--interactive)
            if [[ -t 0 && -t 1 ]]; then options+=(--tty); fi
            if [[ $("$engine" container inspect --format '{{.State.Running}}' "$name" 2> /dev/null) == true ]]; then
              exec "$engine" exec "${options[@]}" "$name" @PROGRAM@ "$@"
            fi
            exec "$engine" run --rm "${options[@]}" --env "@VARIABLE@=$image" "${run[@]}" "$image" "$@"

            """.Replace("@RECORD@", record, StringComparison.Ordinal).Replace("@PROGRAM@", ProgramPath, StringComparison.Ordinal)
            .Replace("@VARIABLE@", ImageVariable, StringComparison.Ordinal)
            .Replace("@FALLBACK@", string.Join('\n', fallback.Split('\n').Select(l => "  " + l.TrimEnd())), StringComparison.Ordinal);
    }

    /// <summary>The variable that names a one-off container's own image, which <c>container install</c> makes the host's container from.</summary>
    public const string ImageVariable = "DBDATAKIT_HOST_IMAGE";

    // a word for bash, in single quotes
    private static string Quote(string word) => "'" + word.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private static long Nanoseconds(TimeSpan span) => span.Ticks * 100;

    private static bool IsWithin(string folder, string parent)
    {
        var full = Path.GetFullPath(folder).TrimEnd('/') + "/";
        return full.StartsWith(Path.GetFullPath(parent).TrimEnd('/') + "/", StringComparison.Ordinal);
    }
}

/// <summary>
/// The host's record of its own container, in <c>&lt;folders&gt;/host-container/</c> (only root reads it): the name of the container of the host
/// that last became ready (<c>name</c>), its image by id (<c>image</c>), and the options of a one-off container of the same definition
/// (<c>run-options</c>, one a line). The host writes it each time it becomes ready, so a host that never became ready (a new image that fails at its
/// start) never takes the record's place, and the machine's <c>dbdatakit</c> command still runs the image of before.
/// Design: docs/host-service.md#the-command-on-the-machine
/// </summary>
public sealed record HostContainerRecord(string Name, string Image, IReadOnlyList<string> RunOptions)
{
    /// <summary>The folder of the record in the host's folders.</summary>
    public static string FolderIn(string folders) => Path.Combine(folders, DbDataKit.Hosting.Startup.HostFolderNames.HostContainerFolder);

    /// <summary>Reads the record, or null when it is not whole.</summary>
    public static HostContainerRecord? Read(string folders)
    {
        var folder = FolderIn(folders);
        string Path(string name) => System.IO.Path.Combine(folder, name);
        if (!File.Exists(Path("name")) || !File.Exists(Path("image")) || !File.Exists(Path("run-options"))) return null;
        return new HostContainerRecord(File.ReadAllText(Path("name")).Trim(), File.ReadAllText(Path("image")).Trim(),
            [.. File.ReadAllLines(Path("run-options")).Where(l => l.Length > 0)]);
    }

    /// <summary>Writes the record, each file through one beside it so the command never reads a file half written; the folder is root's alone.</summary>
    public void Write(string folders)
    {
        var folder = FolderIn(folders);
        Directory.CreateDirectory(folder);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        // the image first and the name last: a command that reads them between two writes runs in the old container or the new image, both right
        Put(folder, "run-options", string.Concat(RunOptions.Select(o => o + "\n")));
        Put(folder, "image", Image + "\n");
        Put(folder, "name", Name + "\n");
    }

    private static void Put(string folder, string name, string text)
    {
        var path = Path.Combine(folder, name);
        var temporary = path + ".new";
        File.WriteAllText(temporary, text, new UTF8Encoding(false));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temporary, path, overwrite: true);
    }
}

/// <summary>
/// What a platform needs to run the host's own container (<see cref="HostContainerSpec"/>); a platform that cannot does not implement it.
/// Design: docs/host-service.md#the-host-in-its-own-image
/// </summary>
public interface IHostContainers
{
    /// <summary>Creates the host's container, not started yet, with the platform's restart policy for it, and returns its id.</summary>
    Task<string> CreateAsync(HostContainerSpec spec, CancellationToken cancel);

    /// <summary>The host containers of the prefix <paramref name="prefix"/>, running or not.</summary>
    Task<IReadOnlyList<ServiceContainer>> HostsAsync(string prefix, CancellationToken cancel);

    /// <summary>The platform's name and version, as the host prints them (<c>Docker 29.1.3</c>, <c>Podman 4.9.3</c>).</summary>
    Task<string> DescribeAsync(CancellationToken cancel);
}

/// <summary>The host's own container, as the program running in it knows it: its name, from <see cref="HostContainerSpec.ContainerVariable"/>.</summary>
public static class HostContainerSelf
{
    /// <summary>The name of the host container this program runs in, or null when it does not run as the host in its own container.</summary>
    public static string? Name => Environment.GetEnvironmentVariable(HostContainerSpec.ContainerVariable) is { Length: > 0 } name ? name : null;

    /// <summary>
    /// Why <paramref name="path"/>, a file named on the machine's <c>dbdatakit</c> command line, is not the machine's file as this program sees it, or
    /// null when it is. The machine's command runs in the host's container or a one-off container of its image, which see only the folders mounted
    /// from the machine (the host's folders, the settings' folder), so a file elsewhere would be written into the container and never reach the
    /// machine. Outside such a container every path is the machine's. <paramref name="mountInfo"/> is the text of <c>/proc/self/mountinfo</c>; a test
    /// gives its own.
    /// </summary>
    public static string? NotOnTheMachine(string path, string? mountInfo = null)
    {
        // the host runs in a container only on Linux; on Windows the host service passes a file's text to the VM itself
        if (OperatingSystem.IsWindows()) return null;
        if (mountInfo is null)
        {
            if (Name is null && Environment.GetEnvironmentVariable(HostContainerSpec.ImageVariable) is not { Length: > 0 }) return null;
            if (!File.Exists("/proc/self/mountinfo")) return null;
            mountInfo = File.ReadAllText("/proc/self/mountinfo");
        }
        var full = Path.GetFullPath(path);
        // a path no mount covers is taken as the container's own
        var (point, type) = ("", "overlay");
        var machine = new List<string>();
        foreach (var line in mountInfo.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            // <id> <parent> <major:minor> <root> <mount point> <options> [optional fields] - <type> <source> <super options>
            var fields = line.Split(' ');
            var dash = Array.IndexOf(fields, "-");
            if (fields.Length < 5 || dash < 0 || dash + 1 >= fields.Length) continue;
            var mounted = Unescape(fields[4]);
            var kind = fields[dash + 1];
            if (mounted != "/" && !Pseudo.Contains(kind) && Directory.Exists(mounted)) machine.Add(mounted);
            if (Within(full, mounted) && mounted.Length >= point.Length) (point, type) = (mounted, kind);
        }
        if (!Pseudo.Contains(type)) return null;
        var seen = machine.Count == 0 ? "none" : string.Join(", ", machine.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        return $"{full} is not a file of the machine here: this command runs in the host's container, which sees only the folders mounted from the machine ({seen}). Name a file in one of them and move it from there, or give - and use the command's standard input or output.";
    }

    // the file systems of the container itself, never the machine's
    private static readonly HashSet<string> Pseudo = new(StringComparer.Ordinal) { "proc", "sysfs", "tmpfs", "devpts", "mqueue", "cgroup", "cgroup2", "overlay", "shm" };

    private static bool Within(string path, string folder) => folder == "/" || path == folder || path.StartsWith(folder.TrimEnd('/') + "/", StringComparison.Ordinal);

    // mountinfo writes a space, a tab, a newline and a backslash in a path as \040, \011, \012 and \134
    private static string Unescape(string field) =>
        field.Replace("\\040", " ", StringComparison.Ordinal).Replace("\\011", "\t", StringComparison.Ordinal).Replace("\\012", "\n", StringComparison.Ordinal)
            .Replace("\\134", "\\", StringComparison.Ordinal);

    /// <summary>The file whose presence says the host in this container is ready: it holds the lock and its services answer. Inside the container only.</summary>
    public const string ReadyFile = "/run/dbdatakit-host/ready";

    /// <summary>The socket in this container on which <c>serve</c> takes a handover request of <c>dbdatakit container handover</c>, run in the same container.</summary>
    public const string ControlSocket = "/run/dbdatakit-host/control.sock";

    /// <summary>The relay folder of a host in its container: the relay is copied there from the image, since the platform mounts only paths of the machine.</summary>
    public static string RelayFolderIn(string folders) => Path.Combine(folders, DbDataKit.Hosting.Startup.HostFolderNames.RelayFolder);

    /// <summary>
    /// Makes <paramref name="target"/> hold the files of <paramref name="relay"/>, each written beside its place and moved over it, so a relay that
    /// runs in a service container keeps the file it opened. Files the image no longer has are removed. Readable by every account, as the services
    /// run the relay as their own.
    /// </summary>
    public static void CopyRelay(string relay, string target)
    {
        Directory.CreateDirectory(target);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(target, (UnixFileMode)Convert.ToInt32("755", 8));
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(relay, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(relay, file);
            wanted.Add(relative);
            var path = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(file))) continue;
            var temporary = path + ".new";
            File.Copy(file, temporary, overwrite: true);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, (UnixFileMode)Convert.ToInt32("644", 8));
            File.Move(temporary, path, overwrite: true);
        }
        foreach (var file in Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories))
            if (!wanted.Contains(Path.GetRelativePath(target, file))) File.Delete(file);
    }

    /// <summary>Text for messages: a duration in whole seconds.</summary>
    public static string Seconds(TimeSpan span) => ((int)Math.Round(span.TotalSeconds)).ToString(CultureInfo.InvariantCulture) + " s";
}
