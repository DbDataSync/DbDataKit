using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using DbDataKit.Delivery;
using DbDataKit.Monitoring;
using DbDataKit.Recovery;
using DbDataKit.State;
using DbDataKit.Trust;
using DbDataKit.Web.Auth;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Server;

/// <summary>
/// What is wrong across the suite, asked of every server the console manages: a server that has not answered for <see cref="Grace"/>, a Runner or Gateway group with no partner, a
/// certificate that ends within the rule's days, a state backup older than the rule's days (twice the server's backup interval when the rule gives none) or one that did not succeed, and a link Monitoring would warn or err about. A Runner and a
/// Gateway raise their own links to the console (<see cref="LinkAlertSource"/>), so their <c>policy</c> and <c>renewal</c> links are not raised here. Only the kinds whose rule is on are
/// asked about. What cannot be asked now, because a server does not answer, keeps what was last told: it is not read as recovered. An answer the console cannot read is that server's problem,
/// told as an alert of its own for that server and logged; the other servers are checked as usual.
/// Design: docs/alerts.md#what-the-console-checks
/// </summary>
/// <param name="ownCertificate">The certificate the console serves now.</param>
/// <param name="ownState">The console's own recovery report, for its backup.</param>
public sealed class ConsoleHealthAlertSource(ConsoleInstances instances, ConsoleRelay relay, ConsoleGroupLinks groups, LinkBook links, IAlertRules rules, AlertStore alerts,
    Func<X509Certificate2?> ownCertificate, Func<CancellationToken, Task<RecoveryState?>> ownState, TimeProvider? time = null, ILogger<ConsoleHealthAlertSource>? log = null) : IAlertSource
{
    /// <summary>How long a server does not answer before it is told, so that a quick restart is not.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(2);

    private const string Console = "console";
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _silentSince = new(StringComparer.Ordinal);
    // the limit of a backup whose service reports no interval: twice the standard one
    private static readonly TimeSpan BackupLimitWhenNoneReported = 2 * DbDataKit.State.StateHousekeepingSettings.Defaults.BackupEvery;

    public async Task<IReadOnlyList<AlertReading>> ReadAsync(CancellationToken cancellationToken)
    {
        var on = rules.Rules().Where(r => r.Enabled).ToDictionary(r => r.Kind, StringComparer.Ordinal);
        var readings = new List<AlertReading>();
        if (!on.Keys.Any(k => k is AlertKinds.ServerDown or AlertKinds.UnlinkedGroup or AlertKinds.CertificateExpiry or AlertKinds.OldBackup or AlertKinds.StaleLink)) return readings;
        var now = _time.GetUtcNow();
        var held = alerts.States().Where(s => s.Status == AlertStateRow.Failing && !s.Source.StartsWith(AlertService.ServerScope, StringComparison.Ordinal))
            .GroupBy(s => s.Source, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        if (on.ContainsKey(AlertKinds.UnlinkedGroup))
            readings.AddRange(groups.Read().Unlinked.Select(u => new AlertReading(AlertKinds.UnlinkedGroup, "unlinked:" + u.Server.InstanceId, u.Warning, Severity.Warning)));

        // the console's own certificate, backup and links
        using (var certificate = ownCertificate() is { } served ? new X509Certificate2(served) : null)
        {
            if (on.TryGetValue(AlertKinds.CertificateExpiry, out var rule) && certificate is not null)
                Certificate(readings, Console, "The console", new DateTimeOffset(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero), rule.EffectiveDays!.Value, now);
        }

        if (on.TryGetValue(AlertKinds.OldBackup, out var backups) && await ownState(cancellationToken) is { BackupDirectory: not null } own)
            Backup(readings, Console, "The console", own.LastBackup, own.LastBackupOutcome, BackupLimit(backups, own.BackupEveryHours), now);
        if (on.ContainsKey(AlertKinds.StaleLink))
            readings.AddRange(links.All().Select(l => l.Evaluate(now)).OfType<LinkFinding>()
                .Select(f => new AlertReading(AlertKinds.StaleLink, $"link:{Console}:{f.Link}:{f.Peer}", "The console: " + f.Message, f.Severity)));

        var servers = instances.All();
        var statuses = await instances.StatusOfAllAsync(cancellationToken);
        foreach (var gone in _silentSince.Keys.Where(id => servers.All(s => s.InstanceId != id)).ToList()) _silentSince.TryRemove(gone, out _);
        foreach (var each in await Task.WhenAll(statuses.Select(s => ServerAsync(s, on, held, now, cancellationToken)))) readings.AddRange(each);
        return readings;
    }

    private async Task<IReadOnlyList<AlertReading>> ServerAsync(InstanceStatus status, IReadOnlyDictionary<string, AlertRule> on, IReadOnlyDictionary<string, AlertStateRow> held,
        DateTimeOffset now, CancellationToken ct)
    {
        var instance = status.Instance;
        var (id, name) = (instance.InstanceId, instance.Name);
        var readings = new List<AlertReading>();
        string[] keys = ["certificate:" + id, "backup:" + id, $"link:{id}:"];

        // what was told of this server's certificate, backup and links stays as it is while it cannot be asked, as severe as it was sent
        void Keep(string key) => readings.AddRange(held.Values.Where(s => s.Source == key || s.Source.StartsWith(key.EndsWith(':') ? key : key + ":", StringComparison.Ordinal))
            .Select(s => new AlertReading(s.Kind, s.Source, s.LastMessage ?? s.Source, Enum.TryParse<Severity>(s.Severity, out var severity) ? severity : Severity.Warning)));

        if (!status.Reachable)
        {
            var since = _silentSince.GetOrAdd(id, now);
            if (on.ContainsKey(AlertKinds.ServerDown) && (now - since >= Grace || held.ContainsKey("down:" + id)))
                readings.Add(new AlertReading(AlertKinds.ServerDown, "down:" + id, $"{name} does not answer the console: {status.Problem ?? "no answer"}.", Severity.Error));
            foreach (var key in keys) Keep(key);
            return readings;
        }

        _silentSince.TryRemove(id, out _);

        // one check of this server: ask, then read the answer into readings of its own, so that an answer that does not read leaves no half of it behind
        async Task CheckAsync(string kind, string key, string path, string about, Action<JsonObject, List<AlertReading>> read)
        {
            try
            {
                var (code, body) = await relay.CallAsConsoleAsync(instance, ServerRole.Viewer, HttpMethod.Get, path, null, ct);
                if (code != 200)
                {
                    Keep(key);
                    return;
                }

                var found = new List<AlertReading>();
                read(body as JsonObject ?? throw new FormatException("The answer is not a JSON object."), found);
                readings.AddRange(found);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                // recovery: a server that stopped answering between the two calls keeps what was told of it, and the next pass asks again
                log?.LogWarning(ex, "{Server} could not be asked for {Path}: {Message}", name, path, ex.Message);
                Keep(key);
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException or ArgumentException or OverflowException)
            {
                // recovery: an answer that cannot be read is this server's problem, told as its own alert; what was told of it stays and the other servers are checked
                log?.LogWarning(ex, "{Server} answered {Path} in a form the console cannot read: {Message}", name, path, ex.Message);
                readings.Add(new AlertReading(kind, key.TrimEnd(':') + ":unreadable", $"{name} answered about its {about} in a form the console cannot read, so it is not checked. The console's log says why.", Severity.Warning));
                Keep(key);
            }
        }

        if (on.TryGetValue(AlertKinds.CertificateExpiry, out var certificate))
            await CheckAsync(AlertKinds.CertificateExpiry, keys[0], CertificatePath, "certificate", (answer, found) =>
            {
                if (answer["not_after"]?.GetValue<DateTimeOffset>() is { } ends) Certificate(found, id, name, ends, certificate.EffectiveDays!.Value, now);
            });

        if (on.TryGetValue(AlertKinds.OldBackup, out var backups))
            await CheckAsync(AlertKinds.OldBackup, keys[1], RecoveryEndpoint.Path, "backup", (report, found) =>
            {
                if (report["state"]?["backup"] is JsonObject backup && backup["directory"]?.GetValue<string>() is not null)
                    Backup(found, id, name, backup["last"]?.GetValue<string>() is { } last ? DateTimeOffset.Parse(last, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) : null,
                        backup["last_outcome"]?.GetValue<string>(), BackupLimit(backups, backup["every_hours"]?.GetValue<double>()), now);
            });

        if (on.ContainsKey(AlertKinds.StaleLink))
        {
            var raisesOwn = instance.Kind is SuiteKinds.Runner or SuiteKinds.Gateway;
            await CheckAsync(AlertKinds.StaleLink, keys[2], SuiteTrustEndpoints.LinksPath, "links", (answer, found) =>
            {
                foreach (var link in (answer["links"] as JsonArray ?? []).OfType<JsonObject>())
                {
                    if (link["finding"]?.GetValue<string>() is not { } finding || link["link"]?.GetValue<string>() is not { } which) continue;
                    if (raisesOwn && which is LinkNames.Policy or LinkNames.Renewal) continue;
                    var severity = Enum.TryParse<Severity>(link["severity"]?.GetValue<string>(), ignoreCase: true, out var parsed) ? parsed : Severity.Warning;
                    found.Add(new AlertReading(AlertKinds.StaleLink, $"{keys[2]}{which}:{link["peer"]?.GetValue<string>()}", $"{name}: {finding}", severity));
                }
            });
        }

        return readings;
    }

    private const string CertificatePath = "/api/v1/certificate";

    private static void Certificate(List<AlertReading> readings, string id, string name, DateTimeOffset ends, int days, DateTimeOffset now)
    {
        if (ends - now > TimeSpan.FromDays(days)) return;
        var when = ends.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
        readings.Add(new AlertReading(AlertKinds.CertificateExpiry, "certificate:" + id, ends <= now ? $"{name}'s certificate ended on {when}." : $"{name}'s certificate ends on {when}.",
            ends <= now ? Severity.Error : Severity.Warning));
    }

    private static TimeSpan BackupLimit(AlertRule rule, double? everyHours) =>
        rule.Days is { } days ? TimeSpan.FromDays(days) : everyHours is > 0 ? TimeSpan.FromHours(2 * everyHours.Value) : BackupLimitWhenNoneReported;

    private static void Backup(List<AlertReading> readings, string id, string name, DateTimeOffset? last, string? outcome, TimeSpan limit, DateTimeOffset now)
    {
        var message = last is not { } at ? $"{name} has no backup of its state yet."
            : outcome is not null && outcome != RunOutcomeNames.Succeeded && outcome != RunOutcomeNames.Running ? $"The last backup of {name}'s state ({at:yyyy-MM-dd HH:mm} UTC) did not succeed."
            : now - at > limit ? $"The last backup of {name}'s state is from {at:yyyy-MM-dd HH:mm} UTC, more than {HealthEvaluator.Span(limit)} ago."
            : null;
        if (message is not null) readings.Add(new AlertReading(AlertKinds.OldBackup, "backup:" + id, message, Severity.Warning));
    }
}
