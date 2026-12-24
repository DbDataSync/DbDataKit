using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Host;

/// <summary>
/// An upgrade of the services to the images of a release, with a way back. Before it changes anything, the host checks the release itself
/// (<see cref="HostRelease"/>) and pulls every new image. Then, with every service stopped, it keeps the way back: the state database as it is (a
/// snapshot on SQL Server, a copy on PostgreSQL, <see cref="IStateWayBack"/>), a copy of each service's host folder, and the images the services ran,
/// in its record <c>&lt;folders&gt;/rollback/rollback.json</c> (<c>host-rollback/1</c>). Last it writes the new images into the settings file, so the
/// host's next start makes each container from its new image, whose first start migrates the state. When the host starts the state database and the
/// release's PostgreSQL image is another image of the same major version, the upgrade also writes that image into the settings file's <c>state</c>
/// section and starts the state container again on it, on the same volume; a release of another major version leaves the state container as it is,
/// since moving the data files to another major version takes a dump and a restore. A rollback stops the services, starts the state container on its
/// old image, puts the state database and the host folders back, and writes the old images into the settings file; the host's next start runs them
/// on the restored state.
/// Its watch would start the stopped services again, so either runs with the host service stopped (<see cref="HostLock"/>), or inside it with its watch
/// paused when the console asked for it (<see cref="HostUpgrades"/>).
/// Design: docs/host-service.md#upgrade-to-a-release
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed partial class HostUpgrade(HostSettings settings, string settingsPath, IServiceContainers platform, ILogger? log = null)
{
    private readonly ILogger log = log ?? NullLogger.Instance;

    /// <summary>The folder of the way back: the record and the copies of the host folders. Only root reaches it.</summary>
    public string Folder => settings.RollbackFolder;

    private string RecordPath => Path.Combine(Folder, HostSettings.WayBackRecordName);

    /// <summary>
    /// Whether the caller holds <see cref="HostLock"/> already: the host service, which runs an upgrade the console asked for with its watch paused
    /// (<see cref="HostUpgrades"/>). Otherwise each command takes the lock, and refuses while the host service runs.
    /// </summary>
    public bool LockHeld { get; init; }

    /// <summary>
    /// The host image the host runs (by its id) and the one a handover moves it to with this upgrade, which the way back records, so a rollback hands the
    /// host back to the image of before; null when the host stays on its image.
    /// </summary>
    public (string Before, string After)? HostMove { get; init; }

    private IDisposable? Lock() => LockHeld ? null : HostLock.Acquire(settings.Folders);

    /// <summary>The services whose image <paramref name="release"/> changes, with the old and the new image.</summary>
    public IReadOnlyList<(string Service, string From, string To)> Changes(ReleaseImages release) =>
        [.. settings.Services.Where(s => release.Images.TryGetValue(s.Name, out var image) && image != s.Image).Select(s => (s.Name, s.Image, release.Images[s.Name]))];

    /// <summary>
    /// Pulls each image of <paramref name="release"/> the machine does not run yet, once the release's attestation names its digest, and checks that
    /// the platform holds it under the digest the release names; throws, naming each image that does not match, before anything is stopped.
    /// </summary>
    public async Task CheckImagesAsync(ReleaseImages release, CancellationToken cancel)
    {
        var problems = new List<string>();
        foreach (var image in Changes(release).Select(c => c.To).Append(release.Runtime).Concat(EgressChanges(release) ? [release.Egress] : [])
            .Concat(StateChanges(release) ? [release.State] : []).Distinct(StringComparer.Ordinal))
            if (await HostRelease.CheckImageAsync(platform, image, release.Attested, cancel) is { } problem) problems.Add(problem);
        if (problems.Count > 0)
            throw new HostUpgradeException($"The images of release {release.Version} do not match what it names, so the host upgrades nothing: {string.Join("; ", problems)}.");
    }

    /// <summary>
    /// Whether <paramref name="release"/> changes the egress sidecar's image: only a settings file that names one has it rewritten, since a file
    /// without the line has no use for the image.
    /// </summary>
    public bool EgressChanges(ReleaseImages release) => settings.Egress is { } egress && egress != release.Egress;

    /// <summary>
    /// Whether <paramref name="release"/> names another PostgreSQL image than the state container the host starts runs; an external server is the
    /// administrator's to upgrade.
    /// </summary>
    public bool StateChanges(ReleaseImages release) => settings.State is { Image: { } image } && image != release.State;

    /// <summary>
    /// Whether the state container moves to the release's PostgreSQL image, read from the two images once the release's is on the machine: it moves
    /// when both are the same major version (<see cref="HostStateServer.MajorOf"/>). Otherwise the answer says why it stays, which the upgrade logs
    /// and returns.
    /// </summary>
    public async Task<(bool Move, string? Kept)> StateMoveAsync(ReleaseImages release, CancellationToken cancel)
    {
        if (!StateChanges(release)) return (false, null);
        var current = settings.State!.Image!;
        var from = await platform.ImageAsync(current, cancel) is { } a ? HostStateServer.MajorOf(a) : null;
        var to = await platform.ImageAsync(release.State, cancel) is { } b ? HostStateServer.MajorOf(b) : null;
        if (from is not null && from == to) return (true, null);
        if (from is null || to is null)
            return (false, $"The state container stays on {current}: the host cannot tell the PostgreSQL major version of {(from is null ? current : release.State)}, which sets no {HostStateServer.MajorVariable}. Moving the state database to {release.State} is a step of its own: a dump of the database and a restore into a container of that image.");
        return (false, $"The state container stays on {current}, PostgreSQL {from}: the release's state image {release.State} is PostgreSQL {to}, which does not read the data files of PostgreSQL {from}. Moving the state database to it is a step of its own: a dump of the database and a restore into a container of the new image.");
    }

    /// <summary>The way back an earlier upgrade kept, or null when there is none.</summary>
    public HostRollbackRecord? Pending() => File.Exists(RecordPath) ? HostRollbackRecord.Read(RecordPath) : null;

    /// <summary>
    /// Upgrades the services the settings name to the images of <paramref name="release"/>. Every image is checked before anything is stopped; then
    /// the way back is taken and the settings file rewritten. An earlier way back is dropped first, since SQL Server reverts a database only to its
    /// one snapshot. <paramref name="admin"/> is the administrator's login an external state server needs; a state container needs none.
    /// </summary>
    /// <returns>
    /// The services whose image changes, with the old and the new image (the state container as <c>state</c> when it moves); empty when the machine
    /// runs the release already. With them, why the state container stays on its image when the release names another it cannot move to.
    /// </returns>
    public async Task<HostUpgradeResult> UpgradeAsync(ReleaseImages release, HostAdminLogin? admin, CancellationToken cancel)
    {
        using var held = Lock();
        var changes = Changes(release);
        var runtimeChanges = release.Runtime != settings.Runtime;
        var hostMoves = HostMove is { } move && move.Before != move.After;
        if (changes.Count == 0 && !runtimeChanges && !EgressChanges(release) && !StateChanges(release) && !hostMoves) return new([], null, false);

        // the release, checked by the host itself: each image the platform holds after the pull is the one the release names
        await CheckImagesAsync(release, cancel);
        var (moveState, kept) = await StateMoveAsync(release, cancel);
        if (changes.Count == 0 && !runtimeChanges && !EgressChanges(release) && !moveState && !hostMoves) return new([], kept, false);
        var stateBefore = settings.State?.Image;
        var stateAfter = moveState ? release.State : stateBefore;

        var state = await WayBackAsync(settings, admin, cancel);
        if (Pending() is { } earlier)
        {
            log.LogInformation("The host drops the way back of the earlier upgrade to {Release}: an upgrade keeps one way back.", earlier.Release);
            await state.DropAsync(cancel);
        }
        // copies an upgrade left without a record (it stopped before it wrote one) are of no use
        if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
        await StopServicesAsync(cancel);
        log.LogInformation("The host keeps the state database {Database} as it is, in {Copy}.", state.Database, state.Copy);
        await state.TakeAsync(cancel);
        try
        {
            MakeFolder();
            foreach (var service in settings.Services) HostFolderCopy.Copy(HostFolder(service.Name), Path.Combine(Folder, "folders", service.Name));
            new HostRollbackRecord(release.Version, release.Commit, DateTimeOffset.UtcNow, Images(settings), settings.Runtime,
                settings.Services.ToDictionary(s => s.Name, s => release.Images.GetValueOrDefault(s.Name) ?? s.Image, StringComparer.Ordinal), release.Runtime,
                settings.Egress, settings.Egress is null ? null : release.Egress, state.Kind, state.Database, state.Copy, [.. settings.Services.Select(s => s.Name)])
            {
                BeforeState = stateBefore,
                AfterState = stateAfter,
                BeforeHost = HostMove?.Before,
                AfterHost = HostMove?.After,
            }.Write(RecordPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // without its record the way back cannot be used: it is dropped, and the settings still name the images the services ran
            var problem = $"The host could not keep the copies of the host folders in {Folder}: {e.Message}. Nothing was upgraded; start the host service again.";
            try
            {
                await state.DropAsync(cancel);
                if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
            }
            catch (Exception again) when (again is HostUpgradeException or IOException or UnauthorizedAccessException)
            {
                throw new HostUpgradeException($"{problem} Dropping the way back it had taken failed too ({again.Message}); drop {state.Copy} by hand.", new AggregateException(e, again));
            }
            throw new HostUpgradeException(problem, e);
        }
        HostSettingsText.Rewrite(settingsPath, release.Images, release.Runtime, settings.Egress is null ? null : release.Egress, moveState ? release.State : null);
        if (!moveState) return new(changes, kept, true);

        // the state container on the release's image, on the same volume, once the way back is kept; the services are stopped meanwhile
        log.LogInformation("The host starts the state database again on the release's image {Image}, on its volume.", release.State);
        if (await new HostStateServer(WithStateImage(release.State), platform, log).EnsureAsync(cancel) is null)
            throw new HostUpgradeException($"The state database does not start on the release's image {release.State}; the host's output says why. {settingsPath} names the release's images, and the way back is kept: roll back with `dbdatakit upgrade rollback`, which starts the state database on {stateBefore} again.");
        return new([.. changes, (HostStateServer.Service, stateBefore!, release.State)], null, true);
    }

    // the settings with the state container on another image
    private HostSettings WithStateImage(string image) => settings with { State = settings.State! with { Image = image } };

    /// <summary>
    /// Rolls back the upgrade the record names: stops the services, puts the state database and each host folder back as they were before it, and
    /// writes the images the services ran then into the settings file. The way back is used up.
    /// </summary>
    public async Task<HostRollbackRecord> RollbackAsync(HostAdminLogin? admin, CancellationToken cancel)
    {
        using var held = Lock();
        var record = Pending() ?? throw new HostUpgradeException($"There is no upgrade to roll back: {RecordPath} is not there.");
        // the state container goes back to the image it ran before the upgrade, then the state is put back in it
        var stateMoved = record.BeforeState is not null && settings.State?.Image is not null && record.BeforeState != settings.State.Image;
        if (stateMoved) await StopServicesAsync(cancel);
        var state = await WayBackAsync(stateMoved ? WithStateImage(record.BeforeState!) : settings, admin, cancel);
        if (state.Kind != record.StateKind || state.Copy != record.Copy)
            throw new HostUpgradeException($"The way back in {RecordPath} is the {record.StateKind} {record.Copy}, and the settings now name a state database whose way back would be the {state.Kind} {state.Copy}; put the settings' `state` back as it was at the upgrade.");
        await StopServicesAsync(cancel);
        log.LogInformation("The host puts the state database {Database} back as it was before the upgrade to {Release}.", state.Database, record.Release);
        await state.RestoreAsync(cancel);
        foreach (var service in record.Folders)
        {
            var copy = Path.Combine(Folder, "folders", service);
            if (Directory.Exists(copy)) HostFolderCopy.Replace(copy, HostFolder(service));
        }
        HostSettingsText.Rewrite(settingsPath, record.Before, record.BeforeRuntime, record.BeforeEgress, stateMoved ? record.BeforeState : null);
        Directory.Delete(Folder, recursive: true);
        return record;
    }

    /// <summary>Keeps the upgrade: drops the way back the record names, the snapshot or the copy and the host folders' copies.</summary>
    public async Task<HostRollbackRecord> FinishAsync(HostAdminLogin? admin, CancellationToken cancel)
    {
        using var held = Lock();
        var record = Pending() ?? throw new HostUpgradeException($"There is no way back to drop: {RecordPath} is not there.");
        await (await WayBackAsync(settings, admin, cancel)).DropAsync(cancel);
        Directory.Delete(Folder, recursive: true);
        return record;
    }

    // the way back of the state database the settings name; a state container answers to the host itself, an external server only to an administrator
    private async Task<IStateWayBack> WayBackAsync(HostSettings settings, HostAdminLogin? admin, CancellationToken cancel)
    {
        if (settings.State is not { } state)
            throw new HostUpgradeException($"{settingsPath} names no state database (`state`), so the host cannot keep the services' state before the new images migrate it. Name it in the settings, or change the images in the settings by hand, with no way back.");
        if (state.Image is not null)
        {
            var container = await new HostStateServer(settings, platform, log).EnsureAsync(cancel)
                ?? throw new HostUpgradeException("The state database's container does not answer, so the host cannot keep the state before the upgrade; the host's output says why.");
            return new PostgresWayBack(new PsqlInContainer(platform, container), HostStateDatabase.ContainerDatabase);
        }
        if (admin is null)
            throw new HostUpgradeException($"The state database is on an external server, and the host keeps its way back there through an administrator's login: name it with --admin <login>; the host asks for its password, or reads it when it is piped in.");
        return state.Engine == EngineNames.SqlServer
            ? new SqlServerWayBack(state.Connection, admin)
            : new PostgresWayBack(new NpgsqlAdmin(state.Connection, admin), HostStateServer.DatabaseOf(state.Connection));
    }

    // every service of the machine, since they share the state database; the console last, so the others do not lose it while they still run
    private async Task StopServicesAsync(CancellationToken cancel)
    {
        foreach (var service in settings.Services.Reverse())
        {
            var found = await platform.FindAsync($"{settings.Prefix}-{service.Name}", cancel);
            if (found is not { State: ServiceContainerState.Running } || found.Host != settings.Prefix) continue;
            log.LogInformation("The host stops the {Service}'s container {Container}.", service.Name, found.Name);
            await platform.StopAsync(found.Id, ServiceHost.StopSeconds, cancel);
        }
    }

    private string HostFolder(string service) => Path.Combine(settings.Folders, service);

    private void MakeFolder()
    {
        Directory.CreateDirectory(Folder);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static Dictionary<string, string> Images(HostSettings settings) => settings.Services.ToDictionary(s => s.Name, s => s.Image, StringComparer.Ordinal);
}

/// <summary>
/// The host's record of a way back, <c>&lt;folders&gt;/rollback/rollback.json</c> (<c>host-rollback/1</c>): the release upgraded to and the commit it
/// was built from, when, the images
/// each service ran before and after (with the runtime image, the egress sidecar's image, the state container's image and the host's own image), the
/// way back of the state database and the services whose host folders were copied.
/// </summary>
public sealed record HostRollbackRecord(
    string Release, string Commit, DateTimeOffset Taken, IReadOnlyDictionary<string, string> Before, string? BeforeRuntime, IReadOnlyDictionary<string, string> After,
    string? AfterRuntime, string? BeforeEgress, string? AfterEgress, string StateKind, string Database, string Copy, IReadOnlyList<string> Folders)
{
    /// <summary>The schema of the host's record of a way back.</summary>
    public const string Schema = "host-rollback/1";

    /// <summary>The image of the state container the host started before the upgrade; null for an external server.</summary>
    public string? BeforeState { get; init; }

    /// <summary>The image of the state container after the upgrade: the release's when it moved, else the one before.</summary>
    public string? AfterState { get; init; }

    /// <summary>The host image the host ran before the upgrade, by its id; null when the host did not run from its image or did not move.</summary>
    public string? BeforeHost { get; init; }

    /// <summary>The host image the upgrade handed the host over to; null when the host stayed on its image.</summary>
    public string? AfterHost { get; init; }

    /// <summary>Reads a record; another schema, or a record that is not whole, fails naming the file.</summary>
    public static HostRollbackRecord Read(string path)
    {
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(path))?.AsObject() ?? throw new JsonException("the file is empty");
            if (root["schema"]?.GetValue<string>() is not Schema and var schema)
                throw new HostUpgradeException($"{path}: the record is `{schema}`, and this host reads `{Schema}`.");
            var state = root["state"]!.AsObject();
            return new HostRollbackRecord(root["release"]!.GetValue<string>(), root["commit"]!.GetValue<string>(), root["taken"]!.GetValue<DateTimeOffset>(), Map(root["before"]!["images"]!),
                root["before"]!["runtime"]?.GetValue<string>(), Map(root["after"]!["images"]!), root["after"]!["runtime"]?.GetValue<string>(),
                root["before"]!["egress"]?.GetValue<string>(), root["after"]!["egress"]?.GetValue<string>(), state["kind"]!.GetValue<string>(), state["database"]!.GetValue<string>(), state["copy"]!.GetValue<string>(),
                [.. root["folders"]!.AsArray().Select(f => f!.GetValue<string>())])
            {
                BeforeState = root["before"]!["state"]?.GetValue<string>(),
                AfterState = root["after"]!["state"]?.GetValue<string>(),
                BeforeHost = root["before"]!["host"]?.GetValue<string>(),
                AfterHost = root["after"]!["host"]?.GetValue<string>(),
            };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NullReferenceException or FormatException)
        {
            if (e is HostUpgradeException) throw;
            throw new HostUpgradeException($"{path}: the host's record of its way back cannot be read ({e.Message}).", e);
        }
    }

    /// <summary>Writes the record, readable by root alone, through a file beside it so a record is never half written.</summary>
    public void Write(string path)
    {
        var root = new JsonObject
        {
            ["schema"] = Schema,
            ["release"] = Release,
            ["commit"] = Commit,
            ["taken"] = Taken.ToString("O"),
            ["before"] = new JsonObject { ["images"] = Node(Before), ["runtime"] = BeforeRuntime, ["egress"] = BeforeEgress, ["state"] = BeforeState, ["host"] = BeforeHost },
            ["after"] = new JsonObject { ["images"] = Node(After), ["runtime"] = AfterRuntime, ["egress"] = AfterEgress, ["state"] = AfterState, ["host"] = AfterHost },
            ["state"] = new JsonObject { ["kind"] = StateKind, ["database"] = Database, ["copy"] = Copy },
            ["folders"] = new JsonArray([.. Folders.Select(f => (JsonNode)f)]),
        };
        var temporary = path + ".new";
        File.WriteAllText(temporary, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temporary, path, overwrite: true);
    }

    private static Dictionary<string, string> Map(JsonNode node) =>
        node.AsObject().ToDictionary(p => p.Key, p => p.Value!.GetValue<string>(), StringComparer.Ordinal);

    private static JsonObject Node(IReadOnlyDictionary<string, string> map) => new([.. map.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))]);
}

/// <summary>
/// The lock <c>serve</c> holds while it runs, the file <c>&lt;folders&gt;/host.lock</c>: an upgrade and a rollback take it too, so they never run while
/// the host's watch would start the services they stop. The lock ends with the process that holds it.
/// </summary>
public static class HostLock
{
    /// <summary>The lock file in <paramref name="folders"/>.</summary>
    public static string PathIn(string folders) => System.IO.Path.Combine(folders, DbDataKit.Hosting.Startup.HostFolderNames.HostLockFile);

    /// <summary>Takes the lock, or fails saying the host service runs.</summary>
    public static IDisposable Acquire(string folders)
    {
        try
        {
            // FileShare.None takes an exclusive flock on Linux, which a second process cannot take while the first holds it
            var stream = new FileStream(PathIn(folders), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(stream.SafeFileHandle, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return stream;
        }
        catch (IOException e) when (e is not FileNotFoundException and not DirectoryNotFoundException)
        {
            throw new HostUpgradeException($"The host service runs (it holds {PathIn(folders)}): run the command through the machine's dbdatakit command, which hands it to the host in its container, or stop the host started by hand first. The service containers keep running while it is stopped.", e);
        }
    }
}

/// <summary>
/// Copies of the host folders, made by the host as root: every file, folder and link with its owner, group and mode, so a copy put back is what
/// the service's account had.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public static partial class HostFolderCopy
{
    /// <summary>Copies the tree <paramref name="from"/> to <paramref name="to"/>, which must not be there yet. A folder that is not there copies nothing.</summary>
    public static void Copy(string from, string to)
    {
        if (!Directory.Exists(from)) return;
        Directory.CreateDirectory(to);
        Same(from, to);
        CopyChildren(from, to);
    }

    /// <summary>Makes <paramref name="folder"/> hold what <paramref name="copy"/> holds: its entries are removed, then the copy's copied in.</summary>
    public static void Replace(string copy, string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
        {
            if (entry is DirectoryInfo directory && directory.LinkTarget is null) directory.Delete(recursive: true);
            else entry.Delete();
        }
        Same(copy, folder);
        CopyChildren(copy, folder);
    }

    private static void CopyChildren(string from, string to)
    {
        foreach (var entry in new DirectoryInfo(from).EnumerateFileSystemInfos())
        {
            var target = Path.Combine(to, entry.Name);
            if (entry.LinkTarget is { } link)
            {
                File.CreateSymbolicLink(target, link);
                Own(entry.FullName, target);
            }
            else if (entry is DirectoryInfo)
            {
                Directory.CreateDirectory(target);
                Same(entry.FullName, target);
                CopyChildren(entry.FullName, target);
            }
            else
            {
                File.Copy(entry.FullName, target);
                Same(entry.FullName, target);
            }
        }
    }

    // the owner, group and mode of `from` on `to`; the owner only where it differs, so a test that runs as its own account copies its own files
    private static void Same(string from, string to)
    {
        Own(from, to);
        File.SetUnixFileMode(to, (UnixFileMode)HostFolders.Stat(from).Mode);
    }

    private static void Own(string from, string to)
    {
        var source = HostFolders.Stat(from);
        var target = HostFolders.Stat(to);
        if ((source.Uid, source.Gid) == (target.Uid, target.Gid)) return;
        if (Lchown(to, (uint)source.Uid, (uint)source.Gid) != 0)
            throw new IOException($"The host could not give {to} the owner {source.Uid}:{source.Gid} of {from} (errno {Marshal.GetLastPInvokeError()}).");
    }

    [LibraryImport("libc", EntryPoint = "lchown", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Lchown(string path, uint owner, uint group);
}

/// <summary>
/// Rewrites the images in the host's settings file and leaves every other line as the administrator wrote it: the <c>image:</c> line of each service,
/// the <c>runtime:</c> line, the <c>egress:</c> line and the <c>image:</c> line of the <c>state</c> section. The file is read back before it takes the
/// old one's place.
/// </summary>
public static partial class HostSettingsText
{
    /// <summary>
    /// Writes <paramref name="images"/> (by service), <paramref name="runtime"/> and <paramref name="egress"/> into the settings file at
    /// <paramref name="path"/>. A service the file does not run is passed over; a null runtime removes the line; a null egress image leaves the file's
    /// <c>egress:</c> line as it is, and an egress image is written only over a line the file has. A null <paramref name="state"/> leaves the state
    /// section's image as it is.
    /// </summary>
    public static void Rewrite(string path, IReadOnlyDictionary<string, string> images, string? runtime, string? egress = null, string? state = null)
    {
        var text = WithImages(File.ReadAllText(path), images, runtime, egress, state);
        var temporary = path + ".new";
        File.WriteAllText(temporary, text);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, File.GetUnixFileMode(path));
        try
        {
            var read = HostSettingsFile.Load(temporary);
            foreach (var service in read.Services.Where(s => images.ContainsKey(s.Name) && images[s.Name] != s.Image))
                throw new HostUpgradeException($"{path}: the host could not write the {service.Name}'s image into the file; write each service's image on a line of its own, `image: <image>`.");
            if (state is not null && read.State?.Image != state)
                throw new HostUpgradeException($"{path}: the host could not write the state database's image into the file; write it on a line of its own in the `state` section, `image: <image>`.");
        }
        catch (Exception e) when (e is HostSettingsException or HostUpgradeException)
        {
            File.Delete(temporary);
            if (e is HostUpgradeException) throw;
            throw new HostUpgradeException($"{path}: the file with the new images would not be read: {e.Message}", e);
        }
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>The text of a settings file with the images replaced.</summary>
    public static string WithImages(string text, IReadOnlyDictionary<string, string> images, string? runtime, string? egress = null, string? state = null)
    {
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        string? section = null, service = null;
        var serviceIndent = 0;
        var runtimeWritten = false;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Trim().Length == 0 || line.TrimStart().StartsWith('#')) continue;
            var indent = line.Length - line.TrimStart().Length;
            if (indent == 0)
            {
                section = TopKey().Match(line) is { Success: true } top ? top.Groups[1].Value : null;
                service = null;
                if (section == "runtime")
                {
                    if (runtime is null) lines.RemoveAt(i--);
                    else lines[i] = "runtime: " + runtime + Comment(line);
                    runtimeWritten = true;
                }
                else if (section == "egress" && egress is not null) lines[i] = "egress: " + egress + Comment(line);
                continue;
            }
            if (section == "state" && state is not null && ImageLine().Match(line) is { Success: true } stateImage)
            {
                lines[i] = stateImage.Groups[1].Value + "image: " + state + Comment(line);
                continue;
            }
            if (section != "services") continue;
            if (ServiceKey().Match(line) is { Success: true } key && (service is null || indent <= serviceIndent))
            {
                service = key.Groups[2].Value;
                serviceIndent = indent;
                continue;
            }
            if (service is not null && indent > serviceIndent && ImageLine().Match(line) is { Success: true } image && images.TryGetValue(service, out var named))
                lines[i] = image.Groups[1].Value + "image: " + named + Comment(line);
        }
        if (runtime is not null && !runtimeWritten)
        {
            var schema = lines.FindIndex(l => l.StartsWith("schema:", StringComparison.Ordinal));
            lines.Insert(schema + 1, "runtime: " + runtime);
        }
        return string.Join(newline, lines);
    }

    // a comment after the value, kept as the administrator wrote it
    private static string Comment(string line) => CommentAfter().Match(line) is { Success: true } m ? m.Groups[1].Value : "";

    [GeneratedRegex(@"^([A-Za-z_]+):")]
    private static partial Regex TopKey();

    [GeneratedRegex(@"^(\s+)([a-z]+):\s*(#.*)?$")]
    private static partial Regex ServiceKey();

    [GeneratedRegex(@"^(\s+)image:\s*\S")]
    private static partial Regex ImageLine();

    [GeneratedRegex(@"^[^#]*?\S(\s+#.*)$")]
    private static partial Regex CommentAfter();
}

/// <summary>
/// What an upgrade changed: each service whose image changed, with the old and the new image (<c>state</c> when the state container moved), why
/// the state container stayed on its image when the release names another of another major version, and whether the upgrade kept a way back and
/// wrote the settings file (false when the machine runs the release already).
/// </summary>
public sealed record HostUpgradeResult(IReadOnlyList<(string Service, string From, string To)> Changes, string? StateKept, bool Upgraded);

/// <summary>An upgrade, a rollback or the end of a way back that could not be done; the message says why and what was left as it was.</summary>
public sealed class HostUpgradeException(string message, Exception? inner = null) : InvalidOperationException(message, inner);
