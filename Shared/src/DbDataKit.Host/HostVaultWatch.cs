using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using DbDataKit.Monitoring;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Host;

/// <summary>
/// The snapshots of a zone's OpenBao cluster in the folder the host's settings name (<c>vault: {backup_directory: ...}</c>):
/// <c>vault-&lt;zone&gt;-&lt;date&gt;.snap</c>, one a day, the newest <see cref="Kept"/> kept. A snapshot is OpenBao's own (<c>sys/storage/raft/snapshot</c>),
/// whose contents are encrypted under the cluster's keys, which its seal key protects: it opens only in a cluster unsealed with the zone's seal key.
/// Design: docs/vaults.md#snapshots-of-the-cluster
/// </summary>
/// <param name="folder">The folder of the machine (<see cref="HostSettings.VaultBackupDirectory"/>), or null when the settings name none.</param>
/// <param name="clock">The day each snapshot is named by.</param>
public sealed class HostVaultSnapshots(string? folder, TimeProvider? clock = null)
{
    /// <summary>How many snapshots of a zone the folder keeps, the newest.</summary>
    public const int Kept = 14;

    /// <summary>The age of the newest snapshot at which the link <see cref="LinkNames.Snapshot"/> reaches its deadline; Monitoring raises an error a day before.</summary>
    public static readonly TimeSpan AgeLimit = TimeSpan.FromDays(3);

    private const string Prefix = "vault-";
    private const string Extension = ".snap";

    private readonly TimeProvider clock = clock ?? TimeProvider.System;

    /// <summary>The folder of the snapshots, or null when the settings name none.</summary>
    public string? Folder => folder;

    /// <summary>The name of the snapshot of <paramref name="zone"/> made on <paramref name="day"/>.</summary>
    public static string FileNameOf(string zone, DateOnly day) => $"{Prefix}{zone}-{day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}{Extension}";

    /// <summary>The snapshots of <paramref name="zone"/> in the folder, oldest first; none when no folder is named or it is not there.</summary>
    public IReadOnlyList<string> Of(string zone) =>
        folder is not null && Directory.Exists(folder)
            ? [.. Directory.EnumerateFiles(folder, $"{Prefix}{zone}-*{Extension}").Where(f => DayOf(zone, f) is not null).Order(StringComparer.Ordinal)]
            : [];

    /// <summary>The day a snapshot of <paramref name="zone"/>'s file name says, or null for a file not named as one.</summary>
    public static DateOnly? DayOf(string zone, string path)
    {
        var name = Path.GetFileName(path);
        var start = Prefix + zone + "-";
        if (!name.StartsWith(start, StringComparison.Ordinal) || !name.EndsWith(Extension, StringComparison.Ordinal)) return null;
        return DateOnly.TryParseExact(name[start.Length..^Extension.Length], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
    }

    /// <summary>When the newest snapshot of <paramref name="zone"/> reaches <see cref="AgeLimit"/>, or null when there is none.</summary>
    public DateTimeOffset? Deadline(string zone) =>
        Of(zone) is [.., var newest] ? new DateTimeOffset(DayOf(zone, newest)!.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) + AgeLimit : null;

    /// <summary>
    /// Why the host keeps no snapshots now, or null when it can: no folder is named, or the folder is not the machine's as the host sees it (a host in
    /// its container made before the setting was added does not mount it).
    /// </summary>
    public string? Problem(string zone, string? mountInfo = null)
    {
        if (folder is null)
            return $"no snapshots of the zone '{zone}''s OpenBao cluster are kept: name a folder of the machine in the host's settings, `vault: {{{HostSettingsFile.BackupDirectoryKey}: /backup/vault}}`";
        if (HostContainerSelf.NotOnTheMachine(Path.Combine(folder, FileNameOf(zone, Today)), mountInfo) is not null)
            return $"the host's container does not mount {folder}, which `vault.{HostSettingsFile.BackupDirectoryKey}` names: make the container again with `dbdatakit container handover --image <the host image it runs>`";
        return null;
    }

    /// <summary>Whether today's snapshot of <paramref name="zone"/> is due: a folder is named, it is mounted, and it holds none of today.</summary>
    public bool Due(string zone, string? mountInfo = null) => Problem(zone, mountInfo) is null && !File.Exists(Path.Combine(folder!, FileNameOf(zone, Today)));

    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    /// <summary>
    /// Writes today's snapshot of <paramref name="zone"/> from <paramref name="snapshot"/>, readable by root alone, and keeps the newest <see cref="Kept"/>;
    /// returns its path. A stop half way leaves no file under the snapshot's name.
    /// </summary>
    public async Task<string> WriteAsync(string zone, Stream snapshot, CancellationToken cancel)
    {
        var path = Path.Combine(folder ?? throw new InvalidOperationException("The host's settings name no folder for the vault's snapshots."), FileNameOf(zone, Today));
        Directory.CreateDirectory(folder);
        var temporary = path + "." + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4)) + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var file = new FileStream(temporary, options))
            {
                await snapshot.CopyToAsync(file, cancel);
                await file.FlushAsync(cancel);
                file.Flush(flushToDisk: true);
                if (file.Length == 0) throw new OpenBaoCallException("GET v1/sys/storage/raft/snapshot answered an empty snapshot");
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
        foreach (var old in Of(zone).SkipLast(Kept)) File.Delete(old);
        return path;
    }
}

/// <summary>
/// Watches the OpenBao node the trust policy places on this machine, as the node itself: every <see cref="Interval"/> the host signs in with the
/// node's certificate under the role <c>dbdatakit-nodes</c>, reads the cluster's autopilot state (<c>sys/storage/raft/autopilot/state</c>) and records
/// it as the link <see cref="LinkNames.Raft"/>, takes the day's snapshot when one is due and records the newest snapshot's age as the link
/// <see cref="LinkNames.Snapshot"/>, then revokes its sign-in. The host gives its links to the console with its health.
/// Design: docs/vaults.md#the-clusters-health-in-monitoring
/// </summary>
/// <param name="secrets">The node's certificate and key, which the host signs in with.</param>
/// <param name="client">A client of the node's API that takes only the node's own certificate and presents the given one.</param>
/// <param name="snapshots">The snapshots' folder from the host's settings.</param>
/// <param name="links">The host's link health.</param>
/// <param name="clock">The clock.</param>
/// <param name="log">Where failures are written; never a token.</param>
public sealed class HostVaultWatch(HostVaultSecrets secrets, Func<HostVaultNodeSettings, System.Security.Cryptography.X509Certificates.X509Certificate2, HttpClient> client,
    HostVaultSnapshots snapshots, LinkBook links, TimeProvider? clock = null, ILogger? log = null)
{
    /// <summary>How often the host looks at its zone's cluster.</summary>
    public static readonly TimeSpan Interval = DbDataKit.Trust.SuiteTrustKeeper.Interval;

    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly ILogger log = log ?? NullLogger.Instance;
    private DateTimeOffset lookedAt = DateTimeOffset.MinValue;

    /// <summary>The link health this watch records in.</summary>
    public LinkBook Links => links;

    /// <summary>
    /// One look, when <see cref="Interval"/> has passed since the last or <paramref name="now"/> asks for one (the cluster was just set up): the
    /// cluster's health and, when due, the day's snapshot. Every outcome is in the links; nothing is thrown but a cancellation.
    /// </summary>
    public async Task LookAsync(HostVaultNodeSettings node, CancellationToken cancel, bool now = false)
    {
        var at = clock.GetUtcNow();
        if (!now && at - lookedAt < Interval) return;
        lookedAt = at;
        await LookNowAsync(node, cancel);
    }

    /// <summary>
    /// One look now, as <see cref="LookAsync"/> does it, whatever the time since the last; with <paramref name="snapshot"/> false it takes no snapshot,
    /// as <c>dbdatakit status</c> looks.
    /// </summary>
    public async Task LookNowAsync(HostVaultNodeSettings node, CancellationToken cancel, bool snapshot = true)
    {
        var snapshotPeer = snapshots.Folder ?? $"vault.{HostSettingsFile.BackupDirectoryKey}";
        // a host with no folder says so only for the zone's first node: snapshots of one node's host are the cluster's, and the others may keep none
        var problem = snapshots.Problem(node.Zone);
        if (problem is not null && (snapshots.Folder is not null || node.First)) links.Failed(LinkNames.Snapshot, snapshotPeer, LinkFailure.Answer, problem);
        else if (problem is null && snapshots.Deadline(node.Zone) is { } deadline) links.Deadline(LinkNames.Snapshot, snapshotPeer, deadline, AtDeadline(node.Zone));

        using var certificate = secrets.ClientCertificate();
        if (certificate is null)
        {
            links.Failed(LinkNames.Raft, node.ApiAddress, LinkFailure.Certificate, "the host holds no certificate of its vault node to sign in with");
            return;
        }
        string? token = null;
        using var http = client(node, certificate);
        try
        {
            var login = await HostVaultSetUp.SendAsync(http, HttpMethod.Post, $"v1/auth/{DbDataKit.Trust.TrustZoneVault.CertificateMount}/login",
                new JsonObject { ["name"] = DbDataKit.Trust.TrustZoneVault.NodesRole }, null, cancel);
            token = (string?)login["auth"]?["client_token"] ?? throw new OpenBaoCallException("the certificate sign-in answered no token");
            await RaftAsync(http, token, node, cancel);
            if (snapshot && problem is null && snapshots.Due(node.Zone)) await SnapshotAsync(http, token, node, snapshotPeer, cancel);
        }
        catch (Exception e) when (e is HttpRequestException or OpenBaoCallException or IOException or UnauthorizedAccessException
            || (e is TaskCanceledException && !cancel.IsCancellationRequested))
        {
            // retry: the link holds the failure, and the next look tries again
            links.Failed(LinkNames.Raft, node.ApiAddress, Classify(e), e.Message);
            log.LogWarning(e, "The host could not look at the OpenBao cluster of the zone {Zone} through its node {Node}: {Problem}", node.Zone, node.ApiAddress, e.Message);
        }
        finally
        {
            if (token is not null) await RevokeAsync(http, token, node);
        }
    }

    // the autopilot's view of the whole cluster: healthy, or which servers are not and how many may fail
    private async Task RaftAsync(HttpClient http, string token, HostVaultNodeSettings node, CancellationToken cancel)
    {
        var answer = await HostVaultSetUp.SendAsync(http, HttpMethod.Get, "v1/sys/storage/raft/autopilot/state", null, token, cancel);
        var state = answer["data"] as JsonObject ?? answer;
        if ((bool?)state["healthy"] == true)
        {
            links.Succeeded(LinkNames.Raft, node.ApiAddress);
            return;
        }
        var unhealthy = (state["servers"] as JsonObject ?? []).Select(s => s.Value).OfType<JsonObject>().Where(s => (bool?)s["healthy"] != true)
            .Select(s => $"{(string?)s["name"] ?? (string?)s["id"]} ({(string?)s["status"] ?? "unknown"}, last contact {(string?)s["last_contact"] ?? "never"})");
        var names = string.Join(", ", unhealthy);
        links.Failed(LinkNames.Raft, node.ApiAddress, LinkFailure.Answer,
            $"the autopilot of the zone '{node.Zone}''s cluster says it is not healthy: it can lose {(int?)state["failure_tolerance"] ?? 0} more voters; not healthy: {(names.Length > 0 ? names : "none named")}");
    }

    private async Task SnapshotAsync(HttpClient http, string token, HostVaultNodeSettings node, string peer, CancellationToken cancel)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "v1/sys/storage/raft/snapshot");
            request.Headers.Add("X-Vault-Token", token);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            if (!response.IsSuccessStatusCode) throw new OpenBaoCallException($"GET v1/sys/storage/raft/snapshot answered {(int)response.StatusCode}", status: (int)response.StatusCode);
            await using var body = await response.Content.ReadAsStreamAsync(cancel);
            var written = await snapshots.WriteAsync(node.Zone, body, cancel);
            links.Succeeded(LinkNames.Snapshot, peer, snapshots.Deadline(node.Zone), AtDeadline(node.Zone));
            log.LogInformation("The host kept a snapshot of the zone {Zone}'s OpenBao cluster in {Snapshot}.", node.Zone, written);
        }
        catch (Exception e) when (e is HttpRequestException or OpenBaoCallException or IOException or UnauthorizedAccessException)
        {
            // retry: the snapshot is tried again at the next look; the raft link stays as the autopilot said
            links.Failed(LinkNames.Snapshot, peer, Classify(e), e.Message);
            log.LogWarning(e, "The host could not keep a snapshot of the zone {Zone}'s OpenBao cluster in {Folder}: {Problem}", node.Zone, snapshots.Folder, e.Message);
        }
    }

    // the sign-in ends now rather than at its hour; a failure leaves it to end by itself
    private async Task RevokeAsync(HttpClient http, string token, HostVaultNodeSettings node)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await HostVaultSetUp.SendAsync(http, HttpMethod.Post, "v1/auth/token/revoke-self", null, token, timeout.Token);
        }
        catch (Exception e) when (e is HttpRequestException or OpenBaoCallException or TaskCanceledException)
        {
            // recovery: the token ends with its sign-in's time limit
            log.LogDebug(e, "The host could not revoke its sign-in at {Node}; it ends within {Ttl}: {Problem}", node.ApiAddress, HostVaultSetUp.SignInTtl, e.Message);
        }
    }

    private static string AtDeadline(string zone) => $"the newest snapshot of the zone '{zone}''s cluster becomes {HostVaultSnapshots.AgeLimit.TotalDays:0} days old";

    // a refused sign-in or call is the node's refusal; the rest as any link classifies them
    private static LinkFailure Classify(Exception e) => e switch
    {
        OpenBaoCallException { Status: 400 or 401 or 403 } => LinkFailure.Refused,
        OpenBaoCallException or IOException or UnauthorizedAccessException => LinkFailure.Answer,
        _ => LinkBook.Classify(e),
    };
}
