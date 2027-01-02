using System.Globalization;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Monitoring;
using DbDataKit.Trust;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Host;

/// <summary>
/// The audit log of the zone's OpenBao node this host runs, which the node writes on its volume (<see cref="VaultNodeContainerSpec.AuditFolder"/>)
/// because its configuration declares it. The host renames it once a day and has the server open a new one (a SIGHUP), compresses the renamed file,
/// removes files older than the days the console's settings keep, warns before the volume fills, searches it, and sends a copy of each line to the
/// syslog server the settings name. The copy is sent beside the file, never in place of it, so a server that hangs delays the copy and no request.
/// Every read and change of the files goes through a command in the node's container.
/// Design: docs/vaults.md#the-audit-log
/// </summary>
/// <param name="platform">Where the node's container runs.</param>
/// <param name="stateFile">The file the host keeps the settings it was last given, the day of the last rotation and how far the copy has come.</param>
/// <param name="settings">Asks the console for the settings; null on a host that has no console to ask.</param>
/// <param name="links">The host's link health.</param>
/// <param name="clock">The clock.</param>
/// <param name="log">Where failures are written; never a line of the log.</param>
/// <param name="trustDomain">The suite's trust domain, which an entry's name is in (from the root the host holds); an entry read while it is
/// unknown names the caller by its certificate's common name.</param>
public sealed class HostVaultAudit(IServiceContainers platform, string stateFile, Func<CancellationToken, Task<VaultAuditSettings>>? settings = null,
    LinkBook? links = null, TimeProvider? clock = null, ILogger? log = null, Func<string?>? trustDomain = null) : IAsyncDisposable
{
    /// <summary>How often the host looks at the log: asks for the settings, rotates and removes files, checks the volume and sends the copy.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <summary>The volume is running out when it is this full (the share <c>df</c> answers), or has less than <see cref="LowFreeBytes"/> free.</summary>
    public const int FullPercent = 95;

    /// <summary>The free space below which the volume is running out.</summary>
    public const long LowFreeBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>The version of the file the host keeps.</summary>
    public const int Version = 1;

    private const int ChunkBytes = 256 * 1024;
    private const int MaxLineBytes = 8 * 1024 * 1024;
    private static readonly TimeSpan CopyTimeout = TimeSpan.FromSeconds(30);
    private const string Folder = VaultNodeContainerSpec.AuditFolder;
    private const string Current = VaultNodeContainerSpec.AuditFile;

    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly ILogger log = log ?? NullLogger.Instance;
    private readonly SemaphoreSlim files = new(1, 1);
    private readonly CancellationTokenSource stopping = new();
    private readonly Lock record = new();
    private DateTimeOffset lookedAt = DateTimeOffset.MinValue;
    private Task copying = Task.CompletedTask;
    private State? state;

    /// <summary>The settings the host runs with now.</summary>
    public VaultAuditSettings Settings => Load().Settings ?? VaultAuditSettings.Default;

    /// <summary>The copy now running, for a caller that waits for it.</summary>
    public Task Copying => copying;

    /// <summary>One look when <see cref="Interval"/> has passed since the last; the copy runs beside the caller. Nothing is thrown but a cancellation.</summary>
    public async Task LookAsync(HostVaultNodeSettings node, string container, CancellationToken cancel)
    {
        var at = clock.GetUtcNow();
        if (at - lookedAt < Interval) return;
        lookedAt = at;
        await LookNowAsync(node, container, cancel);
    }

    /// <summary>One look now, whatever the time since the last.</summary>
    public async Task LookNowAsync(HostVaultNodeSettings node, string container, CancellationToken cancel)
    {
        await AskSettingsAsync(cancel);
        try
        {
            await files.WaitAsync(cancel);
            try
            {
                await CompressAsync(container, cancel);
                await RotateAsync(container, cancel);
                await RemoveOldAsync(container, cancel);
            }
            finally { files.Release(); }
            await RoomAsync(node, container, cancel);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or HttpRequestException
            || (e is TaskCanceledException && !cancel.IsCancellationRequested))
        {
            // retry: the link holds the failure, and the next look tries again
            links?.Failed(LinkNames.VaultAudit, node.ApiAddress, LinkFailure.Answer, e.Message);
            log.LogWarning(e, "The host could not look after the audit log of the zone {Zone}'s vault node: {Problem}", node.Zone, e.Message);
        }
        if (copying.IsCompleted) copying = CopyAsync(node, container, stopping.Token);
    }

    /// <summary>Searches the node's log for <paramref name="query"/>. Throws <see cref="InvalidOperationException"/> naming why it cannot.</summary>
    public async Task<VaultAuditFound> SearchAsync(HostVaultNodeSettings node, string container, VaultAuditQuery query, CancellationToken cancel)
    {
        if (query.Limit is < 1 or > VaultAuditQuery.MaxEntries) throw new InvalidOperationException($"'limit' is from 1 to {VaultAuditQuery.MaxEntries}, and it is {query.Limit}");
        var to = (query.To ?? clock.GetUtcNow()).ToUniversalTime();
        var from = (query.From ?? to.AddDays(-1)).ToUniversalTime();
        if (from > to) throw new InvalidOperationException("the search's 'from' is after its 'to'");
        var wanted = (query.Certificate ?? "").Trim();
        // the lines are first narrowed in the node by the last part of the name, which every line of that certificate holds, then matched here
        var narrow = wanted.Split(':', ' ', '/').LastOrDefault(p => p.Length > 0) ?? "";
        var entries = new List<VaultAuditEntry>();
        var domain = trustDomain?.Invoke();
        var truncated = false;
        await files.WaitAsync(cancel);
        try
        {
            var day = DateOnly.FromDateTime(from.UtcDateTime).AddDays(-1);
            foreach (var file in (await ListAsync(container, cancel)).Where(f => f.Day is null || f.Day >= day).Reverse())
            {
                var found = await ShAsync(container,
                    """
                    cd "$0" || exit 0
                    { if [ -f "$1.gz" ]; then zcat "$1.gz"; else cat "$1" 2>/dev/null; fi; } | grep -F '"type":"response"' | grep -i -F -- "$2" |
                      awk -v f="$3" -v t="$4" '{ s = substr($0, 10, 19); if (s >= f && s <= t) print }' | tail -n "$5"
                    """,
                    cancel, file.Name, narrow, Stamp(from), Stamp(to), (VaultAuditQuery.MaxEntries + 1).ToString(CultureInfo.InvariantCulture));
                var lines = found.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length > VaultAuditQuery.MaxEntries) truncated = true;
                entries.AddRange(lines.Reverse().Select(l => Parse(l, node.Zone, domain)).Where(e => e is not null && Matches(e, wanted))!);
                if (entries.Count >= query.Limit) break;
            }
        }
        finally { files.Release(); }
        if (entries.Count > query.Limit)
        {
            truncated = true;
            entries.RemoveRange(query.Limit, entries.Count - query.Limit);
        }
        return new VaultAuditFound(node.Zone, node.Node, entries, truncated);
    }

    private static bool Matches(VaultAuditEntry entry, string wanted) =>
        wanted.Length == 0 || entry.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase) || entry.CommonName.Contains(wanted, StringComparison.OrdinalIgnoreCase);

    private static string Stamp(DateTimeOffset at) => at.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>
    /// The entry of one line of the log, or null for a line that is not one. The certificate's suite name is put together from its common name
    /// (<c>runner rn1</c>) and the role that took it, which names the group (<c>dbdatakit-read-runner-eu</c>); <paramref name="zone"/> is the group of
    /// the node's and the reconciler's own roles, and <paramref name="domain"/> the suite's trust domain (null: the entry names the caller by its common name).
    /// </summary>
    public static VaultAuditEntry? Parse(string line, string zone, string? domain = null)
    {
        try
        {
            if (JsonNode.Parse(line) is not JsonObject entry || entry["request"] is not JsonObject request) return null;
            var auth = entry["auth"] as JsonObject;
            var metadata = auth?["metadata"] as JsonObject;
            var common = (string?)metadata?["common_name"] ?? "";
            var role = (string?)metadata?["cert_name"] ?? "";
            var error = (string?)entry["error"];
            return new VaultAuditEntry((string?)entry["time"] ?? "", NameOf(common, role, zone, domain), common, role, (string?)metadata?["serial_number"] ?? "",
                (string?)request["operation"] ?? "", (string?)request["path"] ?? "",
                (bool?)auth?["policy_results"]?["allowed"] != false && error?.Contains("permission denied", StringComparison.Ordinal) != true,
                error?.Trim(), (string?)request["remote_address"]);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // recovery: a line cut short or not of the log's form is no entry
            return null;
        }
    }

    // the caller's suite name from the certificate's common name (kind and instance) and the role it signed in at (its group); the common name when
    // the trust domain is not known or the parts make no name
    private static string NameOf(string common, string role, string zone, string? domain)
    {
        var space = common.IndexOf(' ', StringComparison.Ordinal);
        if (space < 0 || domain is null) return common;
        var (kind, instance) = (common[..space], common[(space + 1)..]);
        var read = HostVaultRules.Prefix + kind;
        var group = role == TrustZoneVault.NodesRole || role == TrustZoneVault.ReconcilerRole ? zone
            : role.StartsWith(read + "-", StringComparison.Ordinal) ? role[(read.Length + 1)..] : null;
        try { return SuiteName.Of(domain, kind, group, instance).ToString(); }
        // recovery: a common name that makes no suite name is shown as the log wrote it
        catch (ArgumentException) { return common; }
    }

    private sealed record LogFile(string Name, DateOnly? Day, int Number);

    // the log's files by age, oldest first, the one written now last; a compressed file is named without its .gz
    private async Task<List<LogFile>> ListAsync(string container, CancellationToken cancel)
    {
        var listed = await ShAsync(container, "ls -1 \"$0\" 2>/dev/null", cancel);
        var all = new Dictionary<string, LogFile>(StringComparer.Ordinal);
        foreach (var raw in listed.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var name = raw.EndsWith(".gz", StringComparison.Ordinal) ? raw[..^3] : raw;
            if (name == Current) all[name] = new LogFile(name, null, 0);
            else if (Dated(name) is { } dated) all[name] = dated;
        }
        return [.. all.Values.OrderBy(f => f.Day ?? DateOnly.MaxValue).ThenBy(f => f.Number)];
    }

    // audit-2026-12-28.log, or audit-2026-12-28.2.log for a second file of a day
    private static LogFile? Dated(string name)
    {
        if (!name.StartsWith("audit-", StringComparison.Ordinal) || !name.EndsWith(".log", StringComparison.Ordinal)) return null;
        var rest = name["audit-".Length..^".log".Length];
        var number = 1;
        if (rest.IndexOf('.') is var dot and >= 0)
        {
            if (!int.TryParse(rest[(dot + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out number)) return null;
            rest = rest[..dot];
        }
        return DateOnly.TryParseExact(rest, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? new LogFile(name, day, number) : null;
    }

    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    private async Task CompressAsync(string container, CancellationToken cancel) =>
        await ShAsync(container, "cd \"$0\" 2>/dev/null || exit 0; for f in audit-*.log; do [ -f \"$f\" ] && gzip -f \"$f\"; done; true", cancel);

    // once a day, the file written so far gets the day before's name and the server is told to open a new one; a server that cannot be told keeps the
    // file under its own name
    private async Task RotateAsync(string container, CancellationToken cancel)
    {
        var kept = Load();
        if (kept.Rotated is null)
        {
            Save(kept with { Rotated = Today });
            return;
        }
        if (kept.Rotated >= Today) return;
        var day = Today.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var existing = (await ListAsync(container, cancel)).Count(f => f.Day == Today.AddDays(-1));
        var name = existing == 0 ? $"audit-{day}.log" : $"audit-{day}.{existing + 1}.log";
        var renamed = await ShAsync(container,
            "cd \"$0\" || exit 0; [ -s audit.log ] || exit 0; mv audit.log \"$1\" || exit 1; kill -HUP 1 || { mv \"$1\" audit.log; exit 1; }; echo renamed", cancel, name);
        kept = Load();
        if (renamed.Trim() == "renamed" && kept.CopyFile == Current) kept = kept with { CopyFile = name };
        Save(kept with { Rotated = Today });
    }

    private async Task RemoveOldAsync(string container, CancellationToken cancel)
    {
        var oldest = Today.AddDays(-Settings.Days);
        var old = (await ListAsync(container, cancel)).Where(f => f.Day < oldest).Select(f => f.Name).ToArray();
        if (old.Length == 0) return;
        await ShAsync(container, "cd \"$0\" || exit 0; for f in \"$@\"; do rm -f \"$f\" \"$f.gz\"; done", cancel, old);
        log.LogInformation("The host removed {Count} files of the vault node's audit log older than {Days} days.", old.Length, Settings.Days);
    }

    // a full volume makes the server answer no request, so the host says so before it is full
    private async Task RoomAsync(HostVaultNodeSettings node, string container, CancellationToken cancel)
    {
        var answer = await ShAsync(container, "df -P -k \"$0\" | tail -n 1", cancel);
        var fields = answer.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 5 || !long.TryParse(fields[3], out var free) || !int.TryParse(fields[4].TrimEnd('%'), out var used))
            throw new InvalidOperationException($"the node's volume answers no size: '{answer.Trim()}'");
        var freeBytes = free * 1024;
        if (freeBytes >= LowFreeBytes && used < FullPercent)
        {
            links?.Succeeded(LinkNames.VaultAudit, node.ApiAddress);
            links?.Deadline(LinkNames.VaultAudit, node.ApiAddress, null, null);
            return;
        }
        var message = $"the volume of the zone '{node.Zone}''s vault node has {freeBytes / (1024 * 1024)} MiB free ({used}% used); once it is full the node answers no request, "
            + "so free space on its disk or keep the audit log for fewer days";
        links?.Failed(LinkNames.VaultAudit, node.ApiAddress, LinkFailure.Answer, message);
        links?.Deadline(LinkNames.VaultAudit, node.ApiAddress, clock.GetUtcNow(), "the vault node stops answering when its volume is full");
        log.LogWarning("{Message}", message);
    }

    private async Task AskSettingsAsync(CancellationToken cancel)
    {
        if (settings is null) return;
        try
        {
            var given = await settings(cancel);
            var kept = Load();
            if (kept.Settings == given) return;
            // a copy to another server, or none, starts again at the current file
            var moved = kept.Settings?.Syslog != given.Syslog;
            Save(kept with { Settings = given, CopyFile = moved ? null : kept.CopyFile, CopyOffset = moved ? 0 : kept.CopyOffset });
            log.LogInformation("The audit log of the vault node is kept {Days} days{Copy}.", given.Days,
                given.Syslog is null ? ", with no copy" : $", with a copy to {given.Syslog}");
        }
        catch (SuiteTrustException e)
        {
            // retry: the host keeps the settings it was last given and asks again at its next look
            log.LogDebug(e, "The host could not ask for the audit log's settings: {Problem}", e.Message);
        }
    }

    // sends each whole line after the last one sent, from the oldest file the copy has not finished to the one written now
    private async Task CopyAsync(HostVaultNodeSettings node, string container, CancellationToken cancel)
    {
        var chosen = Settings;
        if (chosen.Syslog is null || VaultAuditSettings.SyslogAddress(chosen.Syslog) is not { } server) return;
        try
        {
            SyslogConnection? connection = null;
            try
            {
                while (!cancel.IsCancellationRequested && Settings.Syslog == chosen.Syslog)
                {
                    string chunk;
                    await files.WaitAsync(cancel);
                    try
                    {
                        var all = await ListAsync(container, cancel);
                        var kept = Load();
                        // the file the copy was in is gone (removed by its age): go on with the oldest there is
                        var at = all.FindIndex(f => f.Name == kept.CopyFile);
                        if (at < 0)
                        {
                            var first = kept.CopyFile is null ? Current : all.FirstOrDefault()?.Name ?? Current;
                            kept = kept with { CopyFile = first, CopyOffset = 0 };
                            Save(kept);
                            at = all.FindIndex(f => f.Name == first);
                            if (at < 0) return;
                        }
                        chunk = await ReadChunkAsync(container, kept.CopyFile!, kept.CopyOffset, ChunkBytes, cancel);
                        if (chunk.Length > 0 && !chunk.Contains('\n', StringComparison.Ordinal))
                            chunk = await ReadChunkAsync(container, kept.CopyFile!, kept.CopyOffset, MaxLineBytes, cancel);
                        if (chunk.LastIndexOf('\n') < 0)
                        {
                            if (kept.CopyFile == Current || at + 1 >= all.Count) break;
                            Save(kept with { CopyFile = all[at + 1].Name, CopyOffset = 0 });
                            continue;
                        }
                    }
                    finally { files.Release(); }
                    var whole = chunk[..(chunk.LastIndexOf('\n') + 1)];
                    connection ??= await SyslogConnection.OpenAsync(server, chosen.SyslogCa, cancel);
                    await connection.SendAsync(node.Node, whole.Split('\n', StringSplitOptions.RemoveEmptyEntries), clock.GetUtcNow(), cancel);
                    await files.WaitAsync(cancel);
                    try
                    {
                        var kept = Load();
                        if (Settings.Syslog != chosen.Syslog) break;
                        Save(kept with { CopyOffset = kept.CopyOffset + Encoding.UTF8.GetByteCount(whole) });
                    }
                    finally { files.Release(); }
                }
                links?.Succeeded(LinkNames.VaultAuditCopy, chosen.Syslog);
            }
            finally
            {
                if (connection is not null) await connection.DisposeAsync();
            }
        }
        catch (Exception e) when (e is SocketException or IOException or System.Security.Authentication.AuthenticationException or InvalidOperationException
            or HttpRequestException || (e is OperationCanceledException && !cancel.IsCancellationRequested))
        {
            // retry: the copy goes on from the last line sent at the next look; the file on the node holds every line meanwhile
            links?.Failed(LinkNames.VaultAuditCopy, chosen.Syslog, e is SocketException ? LinkFailure.Network : e is System.Security.Authentication.AuthenticationException ? LinkFailure.Certificate : LinkFailure.Answer, e.Message);
            log.LogWarning(e, "The host could not send the copy of the vault node's audit log to {Server}: {Problem}", chosen.Syslog, e.Message);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // the host is stopping
        }
    }

    private async Task<string> ReadChunkAsync(string container, string file, long offset, int bytes, CancellationToken cancel) =>
        await ShAsync(container,
            """
            cd "$0" || exit 0
            { if [ -f "$1.gz" ]; then zcat "$1.gz"; else cat "$1" 2>/dev/null; fi; } | tail -c +"$2" | head -c "$3"
            """,
            cancel, file, (offset + 1).ToString(CultureInfo.InvariantCulture), bytes.ToString(CultureInfo.InvariantCulture));

    // the script runs with the audit folder as $0 and the arguments from $1, so no value is read as part of the script
    private async Task<string> ShAsync(string container, string script, CancellationToken cancel, params string[] arguments)
    {
        var result = await platform.ExecAsync(container, ["sh", "-c", script, Folder, .. arguments], cancel);
        return result.ExitCode == 0 ? result.Stdout
            : throw new InvalidOperationException($"a command in the vault node's container ended with {result.ExitCode}: {result.Stderr.Trim()}");
    }

    private sealed record State
    {
        public int Version { get; init; } = HostVaultAudit.Version;
        public VaultAuditSettings? Settings { get; init; }
        public DateOnly? Rotated { get; init; }
        public string? CopyFile { get; init; }
        public long CopyOffset { get; init; }
    }

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = true };

    private State Load()
    {
        lock (record)
        {
            if (state is not null) return state;
            if (!File.Exists(stateFile)) return state = new State();
            try
            {
                var read = JsonSerializer.Deserialize<State>(File.ReadAllText(stateFile), Json) ?? throw new JsonException("it is empty");
                if (read.Version != Version) throw new JsonException($"it names version {read.Version}, and this host reads version {Version}");
                return state = read;
            }
            catch (JsonException e)
            {
                // recovery: a file that cannot be read starts again with the defaults; the console's settings come again at the next look
                log.LogWarning(e, "{File} cannot be read, so the host starts its record of the audit log again: {Problem}", stateFile, e.Message);
                return state = new State();
            }
        }
    }

    private void Save(State next)
    {
        lock (record)
        {
            state = next;
            Directory.CreateDirectory(Path.GetDirectoryName(stateFile)!);
            var temporary = stateFile + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(next, Json) + "\n");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temporary, stateFile, overwrite: true);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await stopping.CancelAsync();
        await copying;
        stopping.Dispose();
        files.Dispose();
    }

    /// <summary>A connection to a syslog server over TCP or TLS, each message one frame of RFC 6587's octet counting and RFC 5424's form.</summary>
    private sealed class SyslogConnection(TcpClient client, Stream stream) : IAsyncDisposable
    {
        public static async Task<SyslogConnection> OpenAsync((bool Tls, string Host, int Port) server, string? authority, CancellationToken cancel)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(CopyTimeout);
            var client = new TcpClient();
            try
            {
                await client.ConnectAsync(server.Host, server.Port, timeout.Token);
                Stream stream = client.GetStream();
                if (server.Tls)
                {
                    var tls = new SslStream(stream, leaveInnerStreamOpen: false);
                    var options = new SslClientAuthenticationOptions { TargetHost = server.Host };
                    if (authority is not null)
                    {
                        var policy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
                        policy.CustomTrustStore.ImportFromPem(authority);
                        options.CertificateChainPolicy = policy;
                    }
                    await tls.AuthenticateAsClientAsync(options, timeout.Token);
                    stream = tls;
                }
                return new SyslogConnection(client, stream);
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        public async Task SendAsync(string node, IEnumerable<string> lines, DateTimeOffset now, CancellationToken cancel)
        {
            foreach (var line in lines)
            {
                // local0, informational; the line's own time is in its JSON
                var message = Encoding.UTF8.GetBytes($"<134>1 {now.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss.fffZ} {node} dbdatakit-vault - audit - {line}");
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                timeout.CancelAfter(CopyTimeout);
                await stream.WriteAsync(Encoding.ASCII.GetBytes(message.Length.ToString(CultureInfo.InvariantCulture) + " "), timeout.Token);
                await stream.WriteAsync(message, timeout.Token);
                await stream.FlushAsync(timeout.Token);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await stream.DisposeAsync();
            client.Dispose();
        }
    }
}
