using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using DbDataKit.Config.Git;
using DbDataKit.Secrets;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.Hosting;

namespace DbDataKit.Server;

/// <summary>
/// Where one server stands with its part of the central configuration, as the console last found it.
/// </summary>
/// <param name="Expected">The newest central commit that changed the server's part; null while nothing was ever committed for it.</param>
/// <param name="ExpectedDigest">The digest of the part's files at that commit (of no files when there is none).</param>
/// <param name="Held">The central commit the server reports it holds; null when it never received one or was not read.</param>
/// <param name="HeldDigest">The digest of the files it holds.</param>
/// <param name="KeepsCopy">False for a server that answers no read of a copy (a Workspace server, a server of an earlier release).</param>
/// <param name="Reachable">False when the server did not answer the last read; the other values are from the read before.</param>
/// <param name="Taken">How many changes made on the server the last read took into the central repository.</param>
/// <param name="Problem">Why the last pass did not finish, in words; null when it did.</param>
public sealed record ServerConfigCopy(string Server, string Name, string? Expected, string ExpectedDigest, string? Held, string? HeldDigest, DateTimeOffset? ReceivedAt,
    bool KeepsCopy, bool Reachable, DateTimeOffset? CheckedAt, int Taken, string? Problem)
{
    /// <summary>The server does not hold the files of its part as they are in the central repository now.</summary>
    public bool Behind => KeepsCopy && HeldDigest != ExpectedDigest;
}

/// <summary>
/// Keeps every server's local copy of its part of the central configuration (the console's configuration repository) up to date, and takes into the
/// repository the changes each server made to its own files.
/// <para>
/// A server's part is the folder <c>servers/&lt;instance id&gt;/</c> of the repository: the Gateway's whole configuration folder, the Runner's
/// <c>connections/</c>. One pass over a server reads its copy (<c>GET /api/v1/config/copy</c>, as the console itself), commits each change the server
/// recorded in the name of who made it and the files changed by hand in the server's name, then sends the part as it is at its newest commit
/// (<c>PUT</c>) when the server holds other files. The send names the digest of the files the console read, so a change made on the server meanwhile
/// is refused there and taken at the next pass rather than overwritten. When a file changed on both sides, the server's change is committed last.
/// </para>
/// Design: DbDataKit/README.md#the-servers-configuration
/// </summary>
public sealed class ConsoleConfigDistribution(ConsoleConfigRepository config, ConsoleInstances instances, ConsoleRelay relay, ConsoleKeyStore identity, ILogger<ConsoleConfigDistribution> log, TimeProvider? clock = null) : IDisposable
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, ServerConfigCopy> _known = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public void Dispose() => _gate.Dispose();

    /// <summary>The repository folder of one server's part.</summary>
    public static string FolderOf(string instanceId) => ConsoleConfigRepository.ServersFolder + instanceId + "/";

    /// <summary>The part of <paramref name="instanceId"/>: the newest commit that changed it (null when none did) and its files by their path in the server's folder.</summary>
    public (string? Commit, IReadOnlyDictionary<string, string> Files) PartOf(string instanceId)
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
            var (commit, files) = PartOf(instance.InstanceId);
            var digest = LocalConfigCopy.Digest(files);
            return _known.TryGetValue(instance.InstanceId, out var known)
                ? known with { Name = instance.Name, Expected = commit, ExpectedDigest = digest }
                : new ServerConfigCopy(instance.InstanceId, instance.Name, commit, digest, null, null, null, true, true, null, 0, "Not read yet.");
        })];

    /// <summary>One pass over every registered server.</summary>
    public async Task PassAsync(CancellationToken ct)
    {
        foreach (var instance in instances.Registry.All())
        {
            try { await SyncAsync(instance, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "The configuration of {Server} could not be brought up to date", instance.Name);
                Remember(instance, k => k with { Problem = ex.Message, CheckedAt = _clock.GetUtcNow() });
            }
        }
    }

    /// <summary>One pass over one server: take what it changed, then send its part if it holds other files.</summary>
    public async Task<ServerConfigCopy> SyncAsync(RegisteredInstance instance, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return await SyncLockedAsync(instance, ct); }
        finally { _gate.Release(); }
    }

    private async Task<ServerConfigCopy> SyncLockedAsync(RegisteredInstance instance, CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        var (status, body) = await relay.CallAsConsoleAsync(instance, ServerRole.Admin, HttpMethod.Get, ConfigCopyApi.Route, null, ct);
        if (status == 404) return Remember(instance, k => k with { KeepsCopy = false, Reachable = true, CheckedAt = now, Problem = null });
        if (status == 502) return Remember(instance, k => k with { Reachable = false, CheckedAt = now, Problem = Said(status, body, $"{instance.Name} did not answer.") });
        if (status != 200 || body is not JsonObject read) return Remember(instance, k => k with { Reachable = true, CheckedAt = now, Problem = Said(status, body, $"{instance.Name} answered {status} to the read of its copy.") });
        if (!config.Available) return Remember(instance, k => k with { Reachable = true, CheckedAt = now, Problem = "The console's directory could not be kept as a git repository; the console's log says why." });

        // a secret's value never enters the repository: a server whose files hold one is neither taken nor sent to until the value is a reference,
        // so its own change is not overwritten either
        if (LiteralSecret(instance, read) is { } literal) return Remember(instance, k => k with { Reachable = true, CheckedAt = now, Problem = literal });

        var held = read["held"] as JsonObject;
        var taken = Take(instance, read, held is null);

        var (commit, files) = PartOf(instance.InstanceId);
        var digest = LocalConfigCopy.Digest(files);
        string? heldCommit = (string?)held?["commit"], heldDigest = (string?)held?["digest"];
        DateTimeOffset? receivedAt = held?["received_at"]?.GetValue<DateTimeOffset>();
        string? problem = null;
        // a part nothing was ever committed for is sent as the newest commit of the repository, so the server reports one
        var sending = commit ?? config.History(null, 1).FirstOrDefault()?.Sha;
        if (sending is not null && (heldDigest != digest || (commit is not null && heldCommit != commit)))
        {
            var from = (await identity.GetOrCreateAsync(ct)).Id;
            var (sent, answer) = await relay.CallAsConsoleAsync(instance, ServerRole.Admin, HttpMethod.Put, ConfigCopyApi.Route,
                new { commit = sending, digest, basis = (string?)read["local_digest"], from, files }, ct);
            if (sent == 200 && answer?["held"] is JsonObject after)
            {
                (heldCommit, heldDigest, receivedAt) = ((string?)after["commit"], (string?)after["digest"], after["received_at"]?.GetValue<DateTimeOffset>());
                log.LogInformation("{Server} holds the configuration of commit {Commit} now", instance.Name, heldCommit);
            }
            else problem = Said(sent, answer, $"{instance.Name} answered {sent} to the part sent.");
        }
        return Remember(instance, _ => new ServerConfigCopy(instance.InstanceId, instance.Name, commit, digest, heldCommit, heldDigest, receivedAt, true, true, now, taken, problem));
    }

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

    /// <summary>The first file of a server that holds a secret's value as a literal, said for the Servers card, or null when none does.</summary>
    private static string? LiteralSecret(RegisteredInstance instance, JsonObject read)
    {
        foreach (var (path, node) in (read["files"] as JsonObject ?? []).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (!path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)) continue;
            if (CredentialKeyDetector.FindInYaml((string?)node) is [var (key, line), ..])
                return $"{instance.Name} holds a secret's value in {path} at line {line} ({key}). Its configuration is not taken or sent until the value is a secret reference (secret:, env:, file: or dpapi:).";
        }
        return null;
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

    public ConsoleConfigDistributionService(ConsoleConfigDistribution distribution, ConsoleConfigRepository config, ConsoleRelay relay, ILogger<ConsoleConfigDistributionService> log)
    {
        _distribution = distribution;
        _log = log;
        config.Committed += Request;
        relay.Wrote += _ => Request();
    }

    /// <summary>Asks for a pass now.</summary>
    public void Request()
    {
        if (_wake.CurrentCount == 0) _wake.Release();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(FirstWait, stoppingToken); }
        catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await _distribution.PassAsync(stoppingToken); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { _log.LogWarning(ex, "A pass over the servers' configuration failed"); }
            try { await _wake.WaitAsync(Interval, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
