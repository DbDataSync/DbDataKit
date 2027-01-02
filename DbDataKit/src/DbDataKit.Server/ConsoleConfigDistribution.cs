using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using DbDataKit.Config.Git;
using DbDataKit.Secrets;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.Hosting;

namespace DbDataKit.Server;

/// <summary>
/// Where one server stands with its configuration folder (<c>servers/&lt;instance id&gt;/</c> of the central repository), as the console last found it.
/// </summary>
/// <param name="Expected">The newest central commit that changed the server's configuration folder; null while nothing was ever committed for it.</param>
/// <param name="ExpectedDigest">The digest of the folder's files at that commit (of no files when there is none).</param>
/// <param name="Held">The central commit the server reports it holds; null when it never received one or was not read.</param>
/// <param name="HeldDigest">The digest of the files it holds.</param>
/// <param name="KeepsCopy">False for a server that answers no read of a copy (a server of an earlier release).</param>
/// <param name="Reachable">False when the server did not answer the last read; the other values are from the read before.</param>
/// <param name="Taken">How many changes made on the server the last read took into the central repository.</param>
/// <param name="Problem">Why the last pass did not finish, in words; null when it did.</param>
/// <param name="Instances">For a server of a group, where each of its instances stands (the instance the console reached reports them all); empty for a
/// server that keeps no group.</param>
/// <param name="Block">Why nothing is taken from the server or sent to it until a person acts (a conflict, a secret's value); null when nothing is held back.</param>
public sealed record ServerConfigCopy(string Server, string Name, string? Expected, string ExpectedDigest, string? Held, string? HeldDigest, DateTimeOffset? ReceivedAt,
    bool KeepsCopy, bool Reachable, DateTimeOffset? CheckedAt, int Taken, string? Problem, IReadOnlyList<GroupInstanceCopy>? Instances = null, ConfigBlock? Block = null)
{
    /// <summary>The server, or one of its group's instances, does not hold the files of its configuration folder as they are in the central repository now.</summary>
    public bool Behind => KeepsCopy && (HeldDigest != ExpectedDigest || (Instances ?? []).Any(i => i.Digest != ExpectedDigest));

    /// <summary>The instances of the server's group that do not hold its configuration folder as it is now.</summary>
    public IReadOnlyList<GroupInstanceCopy> InstancesBehind => KeepsCopy ? [.. (Instances ?? []).Where(i => i.Digest != ExpectedDigest)] : [];
}

/// <summary>Which side's files a person keeps to end a conflict on a server.</summary>
public enum KeepSide
{
    /// <summary>The server's changed files are taken into the repository over the console's.</summary>
    Server,

    /// <summary>The server's changes are dropped and the console's version of its configuration folder is put in place over them.</summary>
    Console,
}

/// <summary>A replacement the console refuses; the message says why and what to do.</summary>
public sealed class ConfigReplaceException(string message) : InvalidOperationException(message);

/// <summary>
/// Why the console holds a server's configuration back until a person acts: <see cref="ConflictKind"/> (the files both sides changed since
/// <paramref name="Held"/>, the commit the server holds; <paramref name="Central"/> is the console's newest) or <see cref="SecretKind"/> (the file that
/// holds a secret's value).
/// </summary>
public sealed record ConfigBlock(string Kind, IReadOnlyList<string> Files, string? Held, string? Central, string Message)
{
    public const string ConflictKind = "conflict";
    public const string SecretKind = "secret";
}

/// <summary>
/// Keeps every server's local copy of its configuration folder in the central configuration (the console's configuration repository) up to date, and takes into the
/// repository the changes each server made to its own files.
/// <para>
/// A server's configuration folder is the folder <c>servers/&lt;instance id&gt;/</c> of the repository: the Gateway's whole configuration folder, the Runner's
/// <c>connections/</c>. One pass over a server reads its copy (<c>GET /api/v1/config/copy</c>, as the console itself), commits each change the server
/// recorded in the name of who made it and the files changed by hand in the server's name, then sends the folder as it is at its newest commit
/// (<c>PUT</c>) when the server holds other files. The send names the digest of the files the console read, so a change made on the server meanwhile
/// is refused there and taken at the next pass rather than overwritten.
/// </para>
/// <para>
/// Two things stop a server's pass until a person acts, and each fails loudly: on the Servers card, in the console's log, and in the server's own read
/// and log (<see cref="LocalConfigCopy.Report"/>). A file the server and the console both changed since the commit the server holds is a conflict, ended
/// by keeping one side (<see cref="ResolveAsync"/>). A changed file that holds a secret's value is never taken; it is ended by making the value a
/// reference on the server or by keeping the console's version.
/// </para>
/// <para>
/// The console reaches a group at one instance. That instance keeps the folder's files in the group's state and every other instance follows it there
/// (<see cref="GroupConfigCopy"/>); its read lists where each instance stands, and the server is behind while any of them is. A group whose state holds
/// another version of the folder is sent the folder again.
/// </para>
/// Design: DbDataKit/README.md#the-servers-configuration
/// </summary>
public sealed class ConsoleConfigDistribution(ConsoleConfigRepository config, ConsoleInstances instances, ConsoleRelay relay, IConsoleKeys identity, ILogger<ConsoleConfigDistribution> log, TimeProvider? clock = null,
    ConsoleGroupLinks? links = null, ConsoleChannels? channels = null, ConsoleServerAlerts? alerts = null, ConsoleBackupSet? backups = null) : IDisposable
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, ServerConfigCopy> _known = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public void Dispose() => _gate.Dispose();

    /// <summary>The path of one server's configuration folder in the repository.</summary>
    public static string FolderOf(string instanceId) => ConsoleConfigRepository.ServersFolder + instanceId + "/";

    /// <summary>The configuration folder of <paramref name="instanceId"/>: the newest commit that changed it (null when none did) and its files by their path in the server's folder.</summary>
    public (string? Commit, IReadOnlyDictionary<string, string> Files) ConfigFolderOf(string instanceId)
    {
        var folder = FolderOf(instanceId);
        if (config.History(folder, 1) is not [var newest, ..]) return (null, new Dictionary<string, string>());
        var files = config.FilesAt(folder, newest.Sha).ToDictionary(f => f.Key[folder.Length..], f => f.Value, StringComparer.Ordinal);
        return (newest.Sha, files);
    }

    /// <summary>Where every registered server stands: the last pass's findings against the central repository as it is now.</summary>
    public IReadOnlyList<ServerConfigCopy> Statuses() =>
        [.. instances.Registry.All().Select(instance =>
        {
            var (commit, files) = ConfigFolderOf(instance.InstanceId);
            var digest = LocalConfigCopy.Digest(files);
            return _known.TryGetValue(instance.InstanceId, out var known)
                ? known with { Name = instance.Name, Expected = commit, ExpectedDigest = digest }
                : new ServerConfigCopy(instance.InstanceId, instance.Name, commit, digest, null, null, null, true, true, null, 0, "Not read yet.");
        })];

    /// <summary>One pass over every registered server.</summary>
    public async Task PassAsync(CancellationToken ct)
    {
        // a server that joined since the channels list was saved gets its copy of the list before its folder is sent
        channels?.KeepCopies();
        alerts?.KeepCopies();
        backups?.KeepCopies();
        foreach (var instance in instances.Registry.All())
        {
            try { await SyncAsync(instance, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // recovery: the server's page shows the problem, and the next pass tries again
                log.LogWarning(ex, "The configuration of {Server} could not be brought up to date", instance.Name);
                Remember(instance, k => k with { Problem = ex.Message, CheckedAt = _clock.GetUtcNow() });
            }
        }
    }

    /// <summary>One pass over one server: take what it changed, then send its configuration folder if it holds other files.</summary>
    public async Task<ServerConfigCopy> SyncAsync(RegisteredInstance instance, CancellationToken ct)
    {
        channels?.KeepCopies();
        alerts?.KeepCopies();
        backups?.KeepCopies();
        await _gate.WaitAsync(ct);
        ServerConfigCopy result;
        try { result = await SyncLockedAsync(instance, ct); }
        finally { _gate.Release(); }
        // the connections the server's alert channels use go with its folder
        if (alerts is not null && result.Reachable) await alerts.HandOverAsync(instance, ct);
        return result;
    }

    /// <summary>
    /// Gives a server that replaces a lost one the lost server's configuration folder: the files of <c>servers/&lt;from&gt;/</c> are committed into the new server's folder in
    /// the name of the person who asked, and the folder is sent at once. Refused, naming why, when <paramref name="from"/> is still registered (forget it
    /// first, so two servers never run from one folder), when the repository holds no folder of it, or when the new server has a folder of its own already.
    /// Logins are never in it: the new server asks for them again.
    /// Design: DbDataKit/README.md#the-servers-configuration
    /// </summary>
    public async Task<ServerConfigCopy> ReplaceAsync(RegisteredInstance instance, string from, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (from == instance.InstanceId) throw new ConfigReplaceException($"{instance.Name} cannot take over its own configuration.");
            if (instances.Registry.Find(from) is { } still)
                throw new ConfigReplaceException($"{still.Name} is still registered. Forget it first, so two servers do not run from the same configuration folder.");
            var (oldCommit, files) = ConfigFolderOf(from);
            if (oldCommit is null || files.Count == 0) throw new ConfigReplaceException($"The repository holds no configuration folder of '{from}' (servers/{from}/).");
            if (ConfigFolderOf(instance.InstanceId).Files.Count > 0)
                throw new ConfigReplaceException($"{instance.Name} has a configuration folder of its own already (servers/{instance.InstanceId}/); remove it in the repository first if the replaced server's configuration should win.");
            var folder = Path.Combine(config.Directory, "servers", instance.InstanceId);
            var written = new List<string>();
            foreach (var (path, text) in files)
            {
                var target = Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllText(target, text, new System.Text.UTF8Encoding(false));
                written.Add(target);
            }
            config.Commit(written, $"{instance.Name}: the configuration of '{from}', which it replaces (commit {Short(oldCommit)})");
            log.LogInformation("{Server} takes over the configuration of {From}, which it replaces", instance.Name, from);
            return await SyncLockedAsync(instance, ct);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Ends a conflict on one server by keeping one side, then brings it up to date: <see cref="KeepSide.Server"/> takes the server's changed files into
    /// the repository over the console's, <see cref="KeepSide.Console"/> takes nothing from the server and sends the console's version of its folder over its files (on
    /// every instance of its group too).
    /// </summary>
    public async Task<ServerConfigCopy> ResolveAsync(RegisteredInstance instance, KeepSide keep, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return await SyncLockedAsync(instance, ct, keep); }
        finally { _gate.Release(); }
    }

    private async Task<ServerConfigCopy> SyncLockedAsync(RegisteredInstance instance, CancellationToken ct, KeepSide? keep = null)
    {
        var now = _clock.GetUtcNow();
        var (status, body) = await relay.CallAsConsoleAsync(instance, ServerRole.Admin, HttpMethod.Get, ConfigCopyApi.Route, null, ct);
        if (status == 404) return Remember(instance, k => k with { KeepsCopy = false, Reachable = true, CheckedAt = now, Problem = null, Block = null });
        if (status == 502) return Remember(instance, k => k with { Reachable = false, CheckedAt = now, Problem = Said(status, body, $"{instance.Name} did not answer.") });
        if (status != 200 || body is not JsonObject read) return Remember(instance, k => k with { Reachable = true, CheckedAt = now, Problem = Said(status, body, $"{instance.Name} answered {status} to the read of its copy.") });
        if (!config.Available) return Remember(instance, k => k with { Reachable = true, CheckedAt = now, Problem = "The console's directory could not be kept as a git repository; the console's log says why." });

        var held = read["held"] as JsonObject;
        string? heldCommit = (string?)held?["commit"], heldDigest = (string?)held?["digest"];
        DateTimeOffset? receivedAt = held?["received_at"]?.GetValue<DateTimeOffset>();
        var group = InstancesOf(read);
        var (commit, files) = ConfigFolderOf(instance.InstanceId);
        var digest = LocalConfigCopy.Digest(files);
        ServerConfigCopy Blocked(ConfigBlock block) =>
            Remember(instance, _ => new ServerConfigCopy(instance.InstanceId, instance.Name, commit, digest, heldCommit, heldDigest, receivedAt, true, true, now, 0, block.Message, group, block));

        // a secret's value never enters the repository: a server whose changed files hold one is neither taken nor sent to until the value is a
        // reference or a person keeps the console's version, so its own change is not overwritten either
        if (keep != KeepSide.Console && LiteralSecret(instance, read) is { } literal)
            return Blocked(await Hold(instance, read, literal, ct));
        // a file changed on the server and in the console since the commit the server holds: nothing is taken or sent until a person keeps one side
        if (keep is null && Conflict(instance, read, heldCommit, commit, files) is { } conflict)
            return Blocked(await Hold(instance, read, conflict, ct));

        var newGroup = files.Keys.All(CopiedByConsole);
        var taken = keep == KeepSide.Console ? 0 : Take(instance, read, held is null);
        // a server's first folder holds its own files, so its group's links are written after they are taken, never under them; only a group the
        // repository held no files of (the console's own copies aside) is linked by default, so a link an administrator removed stays removed
        if (held is null && keep is null) links?.LinkJoined(instance, defaults: newGroup);
        (commit, files) = ConfigFolderOf(instance.InstanceId);
        digest = LocalConfigCopy.Digest(files);
        string? problem = null;
        // a folder nothing was ever committed for is sent as the newest commit of the repository, so the server reports one; a server of a group whose
        // state holds another version of the folder (or none) is sent the folder again, so the group's other instances follow it
        var sending = commit ?? config.History(null, 1).FirstOrDefault()?.Sha;
        var groupStale = read.TryGetPropertyValue("group_digest", out var shared) && (string?)shared != digest;
        if (sending is not null && (heldDigest != digest || (commit is not null && heldCommit != commit) || groupStale || keep == KeepSide.Console || read["problem"] is not null))
        {
            var from = await identity.IdAsync(ct);
            var (sent, answer) = await relay.CallAsConsoleAsync(instance, ServerRole.Admin, HttpMethod.Put, ConfigCopyApi.Route,
                new { commit = sending, digest, basis = (string?)read["local_digest"], from, files, force = keep == KeepSide.Console }, ct);
            if (sent == 200 && answer is JsonObject after && after["held"] is JsonObject afterHeld)
            {
                (heldCommit, heldDigest, receivedAt) = ((string?)afterHeld["commit"], (string?)afterHeld["digest"], afterHeld["received_at"]?.GetValue<DateTimeOffset>());
                group = InstancesOf(after);
                log.LogInformation("{Server} holds the configuration of commit {Commit} now", instance.Name, heldCommit);
            }
            else problem = Said(sent, answer, $"{instance.Name} answered {sent} to the configuration folder sent.");
        }
        if (keep is { } kept) log.LogInformation("The conflict on {Server} was ended by keeping the {Side}'s version", instance.Name, kept == KeepSide.Server ? "server" : "console");
        return Remember(instance, _ => new ServerConfigCopy(instance.InstanceId, instance.Name, commit, digest, heldCommit, heldDigest, receivedAt, true, true, now, taken, problem, group));
    }

    /// <summary>
    /// The files both the server and the console changed since the commit the server holds, with a different text on each side, or null when there are
    /// none. A server that never held a commit has nothing to conflict with: the console takes its files first.
    /// </summary>
    private ConfigBlock? Conflict(RegisteredInstance instance, JsonObject read, string? heldCommit, string? central, IReadOnlyDictionary<string, string> files)
    {
        if (heldCommit is null) return null;
        var changedHere = (read["files"] as JsonObject ?? []).Select(f => (f.Key, Text: (string?)f.Value)).ToList();
        if (changedHere.Count == 0) return null;
        var folder = FolderOf(instance.InstanceId);
        IReadOnlyDictionary<string, string> before;
        try { before = config.FilesAt(folder, heldCommit).ToDictionary(f => f.Key[folder.Length..], f => f.Value, StringComparer.Ordinal); }
        // a commit this repository does not have (another console's, or one lost with the repository): every file the console holds counts as changed
        catch (GitCommitNotFoundException) { before = new Dictionary<string, string>(); }
        var both = changedHere
            .Where(f => before.GetValueOrDefault(f.Key) != files.GetValueOrDefault(f.Key))
            .Where(f => f.Text != files.GetValueOrDefault(f.Key))
            .Select(f => f.Key).Order(StringComparer.Ordinal).ToList();
        if (both.Count == 0) return null;
        var message = $"{instance.Name} and the console both changed {string.Join(", ", both)} since commit {Short(heldCommit)}, which {instance.Name} holds; the console's newest is " +
            $"{(central is null ? "none" : Short(central))}. Nothing is taken from it or sent to it until a person keeps one side: the server's version or the console's.";
        return new ConfigBlock(ConfigBlock.ConflictKind, both, heldCommit, central, message);
    }

    // tells the server why it is held back, so its own read and log say it too, and logs it once when it is new
    private async Task<ConfigBlock> Hold(RegisteredInstance instance, JsonObject read, ConfigBlock block, CancellationToken ct)
    {
        if ((string?)read["problem"] != block.Message)
        {
            log.LogError("The configuration of {Server} is held back: {Problem}", instance.Name, block.Message);
            var (status, answer) = await relay.CallAsConsoleAsync(instance, ServerRole.Admin, HttpMethod.Put, ConfigCopyApi.Route, new { problem = block.Message }, ct);
            if (status != 200) log.LogWarning("{Server} did not record why its configuration is held back: {Answer}", instance.Name, Said(status, answer, $"it answered {status}."));
        }
        return block;
    }

    /// <summary>
    /// The files the console writes into every Gateway's and Runner's folder of its own accord, before the server's own files are taken: the install's
    /// lifecycle (<see cref="ConsoleChannels"/>) and the alert settings (<see cref="ConsoleServerAlerts"/>). A folder that holds only these is still the
    /// folder of a group the repository has never taken in.
    /// </summary>
    public static bool CopiedByConsole(string path) =>
        path == DbDataKit.Connections.Bindings.LifecycleFile.FileName || path.StartsWith(DbDataKit.Delivery.ServerAlertFolder.Folder, StringComparison.Ordinal);

    private static string Short(string commit) => commit.Length > 7 ? commit[..7] : commit;

    // where each instance of the server's group stands, as the instance read reports them; empty for a server that keeps no group
    private static IReadOnlyList<GroupInstanceCopy> InstancesOf(JsonObject read) =>
        [.. (read["instances"] as JsonArray ?? []).OfType<JsonObject>().Select(i => new GroupInstanceCopy((string?)i["name"] ?? "", (string?)i["commit"], (string?)i["digest"],
            i["checked_at"]?.GetValue<DateTimeOffset>() ?? default, (string?)i["problem"]))];

    /// <summary>
    /// Commits the changes a server reports into its folder of the repository: each recorded change in the name it names, then the files changed by hand
    /// in the server's name. A path that is not a path of a copy is left out and logged: a server writes only under its own folder.
    /// </summary>
    private int Take(RegisteredInstance instance, JsonObject read, bool first)
    {
        var texts = read["files"] as JsonObject ?? [];
        var folder = Path.Combine(config.Directory, "servers", instance.InstanceId);
        var count = 0;
        string Write(string path)
        {
            var target = Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar));
            if ((string?)texts[path] is { } text)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllText(target, text, new System.Text.UTF8Encoding(false));
            }
            else if (File.Exists(target)) File.Delete(target);
            return target;
        }
        bool Safe(string path)
        {
            if (LocalConfigCopy.CheckPath(path) is not { } problem) return true;
            log.LogWarning("{Server} reported a change to '{Path}', which is not a path of a copy ({Problem}); it is left out", instance.Name, path, problem);
            return false;
        }

        foreach (var change in (read["changes"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var paths = (change["paths"] as JsonArray ?? []).Select(p => (string?)p).OfType<string>().Where(texts.ContainsKey).Where(Safe).ToList();
            if (paths.Count == 0) continue;
            var author = new GitAuthor((string?)change["author"]?["name"] is { Length: > 0 } name ? name : instance.Name, (string?)change["author"]?["email"] is { Length: > 0 } email ? email : AddressOf(instance));
            if (config.CommitAs([.. paths.Select(Write)], $"{instance.Name}: {(string?)change["message"]}", author) is not null) count++;
        }
        var byHand = (read["unrecorded"] as JsonArray ?? []).Select(p => (string?)p).OfType<string>().Where(texts.ContainsKey).Where(Safe).ToList();
        if (byHand.Count > 0)
        {
            var message = first ? $"{instance.Name}: its configuration as the console first took it in" : $"{instance.Name}: files changed on its machine";
            if (config.CommitAs([.. byHand.Select(Write)], message, new GitAuthor(instance.Name, AddressOf(instance))) is not null) count++;
        }
        return count;
    }

    /// <summary>The first changed file of a server that holds a secret's value as a literal, named with its line and key (never the value), or null when none does.</summary>
    private static ConfigBlock? LiteralSecret(RegisteredInstance instance, JsonObject read)
    {
        foreach (var (path, node) in (read["files"] as JsonObject ?? []).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (!path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)) continue;
            if ((CredentialKeyDetector.FindInYaml((string?)node) is [var found, ..] ? found : InConnectionString((string?)node)) is var (key, line) && line > 0)
                return new ConfigBlock(ConfigBlock.SecretKind, [path], (string?)read["held"]?["commit"], null,
                    $"{instance.Name} holds a secret's value in {path} at line {line} ({key}). Nothing is taken from it or sent to it until the value is a secret reference " +
                    "(secret:, env:, file: or dpapi:) or a person keeps the console's version.");
        }
        return null;
    }

    // a credential key written out inside a connection string, such as Pwd=... in an ODBC proxy's source: named as the string's key and the credential's key
    private static (string Key, int Line) InConnectionString(string? text)
    {
        var lines = (text ?? "").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var match = System.Text.RegularExpressions.Regex.Match(lines[i], @"^\s*(?<key>connection_string|connectionString)\s*:\s*(?<value>.+?)\s*$");
            if (!match.Success) continue;
            var value = match.Groups["value"].Value;
            if (value.Length >= 2 && (value[0] == '\'' || value[0] == '"') && value[^1] == value[0]) value = value[1..^1].Replace("''", "'", StringComparison.Ordinal);
            if (CredentialKeyDetector.FindInConnectionString(value) is [var finding, ..]) return ($"{match.Groups["key"].Value}: {finding.Key}", i + 1);
        }
        return ("", 0);
    }

    /// <summary>The address a server's own commits carry: its instance id, never a mailbox.</summary>
    public static string AddressOf(RegisteredInstance instance) => $"{instance.InstanceId}@dbdatakit.server";

    private ServerConfigCopy Remember(RegisteredInstance instance, Func<ServerConfigCopy, ServerConfigCopy> change)
    {
        var known = _known.GetValueOrDefault(instance.InstanceId)
            ?? new ServerConfigCopy(instance.InstanceId, instance.Name, null, LocalConfigCopy.Digest(new Dictionary<string, string>()), null, null, null, true, true, null, 0, null);
        var next = change(known);
        _known[instance.InstanceId] = next;
        if (next.Problem is not null) log.LogInformation("The configuration of {Server} is not up to date: {Problem}", instance.Name, next.Problem);
        return next;
    }

    private static string Said(int status, JsonNode? body, string otherwise) => (string?)body?["error"] is { } error ? $"{otherwise.TrimEnd('.')}: {error}" : otherwise;
}

/// <summary>
/// Runs <see cref="ConsoleConfigDistribution"/> over every server the console manages: a short while after the console starts, then every
/// <see cref="Interval"/>, and at once after a commit to the central repository or a change relayed to a server.
/// </summary>
public sealed class ConsoleConfigDistributionService : BackgroundService
{
    /// <summary>How long after the console starts the first pass waits, so a start does nothing but start.</summary>
    public static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(10);

    /// <summary>How often every server is read when nothing asks for a pass sooner: how long a server that missed a change waits at most once it is back.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly ConsoleConfigDistribution _distribution;
    private readonly ILogger<ConsoleConfigDistributionService> _log;
    private readonly SemaphoreSlim _wake = new(0);

    private readonly ConsoleHostEgress? _egress;

    public ConsoleConfigDistributionService(ConsoleConfigDistribution distribution, ConsoleConfigRepository config, ConsoleRelay relay, ILogger<ConsoleConfigDistributionService> log, ConsoleHostEgress? egress = null)
    {
        _distribution = distribution;
        _egress = egress;
        _log = log;
        config.Committed += Request;
        relay.Wrote += _ => Request();
    }

    /// <summary>Asks for a pass now.</summary>
    public void Request()
    {
        if (_wake.CurrentCount == 0) _wake.Release();
    }

    [DbDataKit.Failures.FailureEdge("each pass of the configuration distribution")]
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(FirstWait, stoppingToken); }
        catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await _distribution.PassAsync(stoppingToken); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { DbDataKit.Failures.FailureLog.Fail(_log, ex, "a pass over the servers' configuration", level: Microsoft.Extensions.Logging.LogLevel.Warning); }
            // the egress sidecar of the host this console runs under applies each service's list as the repository has it after the pass
            try
            {
                // the console's own list follows the servers it manages; then the host is given every list as it is now
                _egress?.KeepManaged();
                if (_egress is not null) await _egress.GiveAsync(stoppingToken);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { DbDataKit.Failures.FailureLog.Fail(_log, ex, "giving the host the services' outbound lists", level: Microsoft.Extensions.Logging.LogLevel.Warning); }
            try { await _wake.WaitAsync(Interval, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
