using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using DbDataKit.Hosting.Certificates;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Server;

/// <summary>How the renewal of one certificate stands, for the Servers page: when it was last tried and what went wrong; null fields when nothing did.</summary>
/// <param name="Checked">When the console last asked the server about its certificate.</param>
/// <param name="Problem">Why the last renewal or check did not finish, in words for the person; null when it did.</param>
/// <param name="NotAfter">The end of the certificate the server presents, as it last said.</param>
/// <param name="Renewable">Whether the server makes its certificate itself, so the console can renew it; false for a file or certificate-store certificate.</param>
/// <param name="NamesCovered">Whether the certificate still covers the server's names.</param>
public sealed record CertificateRenewalState(DateTimeOffset? Checked, string? Problem, DateTimeOffset? NotAfter = null, bool? Renewable = null, bool? NamesCovered = null);

/// <summary>
/// The console renews every management certificate of the suite: each paired server's and its own. Every hour it asks each server how its certificate
/// stands; one that is inside its renewal window (<see cref="CertificateOptions.RenewBeforeDays"/> before its end), during the day, or that no longer covers
/// the server's names, is renewed over the link the old certificate authenticates: the server makes and stages its next certificate, the console adds that
/// fingerprint to the server's trust list, tells the server to switch, and confirms with a new connection that the new one is presented. The old entry stays
/// on the list until it ends, so a connection that still holds it keeps working. The console's own certificate is renewed the same way: its next
/// fingerprint goes onto each server's list of this console first, and it switches once every server has it, or regardless once fewer than
/// <see cref="UrgentDays"/> remain. A renewal that fails keeps the old certificate served and is tried again at the next pass; the page shows why.
/// Design: docs/install.md#renewing-the-management-certificates
/// </summary>
public sealed class ConsoleCertificateRenewal(InstanceRegistry registry, ConsoleRelay relay, ManagementCertificate own, ILogger<ConsoleCertificateRenewal> log, TimeProvider? clock = null) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    /// <summary>How long after the start the first pass waits, so a console that starts with many servers is up before it calls them all.</summary>
    public static readonly TimeSpan FirstPass = TimeSpan.FromMinutes(2);

    /// <summary>Below this many days left a renewal runs at any hour, and the console switches its own certificate even when a server did not take its next one.</summary>
    public const int UrgentDays = 7;

    /// <summary>The hours of the console's local day in which a renewal runs (from the first, up to the second), Monday to Friday, so a failure is seen while people are at work.</summary>
    public static readonly (int From, int To) DayHours = (9, 16);

    /// <summary>The key of the console's own certificate in <see cref="States"/>.</summary>
    public const string Own = "";

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, CertificateRenewalState> _states = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _pass = new(1, 1);

    /// <summary>How each renewal stands, by instance id (<see cref="Own"/> for the console's own).</summary>
    public IReadOnlyDictionary<string, CertificateRenewalState> States => _states;

    public int RenewBeforeDays => own.Options.RenewBeforeDays;

    /// <summary>The time on the clock renewals are timed by.</summary>
    public DateTimeOffset Now => _clock.GetUtcNow();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, _clock);
        try
        {
            await Task.Delay(FirstPass, _clock, stoppingToken);
            do
            {
                try { await RunAsync(stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogError(ex, "The pass over the management certificates failed; it runs again in an hour.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    /// <summary>Whether a certificate that ends at <paramref name="notAfter"/> is renewed now: inside its window and during the day, or at any hour once it is urgent.</summary>
    public bool DueNow(DateTimeOffset notAfter, bool namesCovered = true)
    {
        var now = _clock.GetUtcNow();
        var left = notAfter - now;
        if (left.TotalDays < UrgentDays) return true;
        if (left.TotalDays >= RenewBeforeDays && namesCovered) return false;
        var local = TimeZoneInfo.ConvertTime(now, _clock.LocalTimeZone);
        return local.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && local.Hour >= DayHours.From && local.Hour < DayHours.To;
    }

    /// <summary>One pass: the console's own certificate first, then each server's.</summary>
    public async Task RunAsync(CancellationToken ct = default)
    {
        await _pass.WaitAsync(ct);
        try
        {
            await RenewOwnAsync(ct);
            foreach (var instance in registry.All()) await RenewAsync(instance.InstanceId, ct);
        }
        finally { _pass.Release(); }
    }

    /// <summary>Checks one server's certificate and renews it when it is due. Its trust list loses the entries that ended.</summary>
    public async Task RenewAsync(string instanceId, CancellationToken ct = default)
    {
        if (registry.Find(instanceId) is not { } instance) return;
        var now = _clock.GetUtcNow();
        void Note(string? problem, JsonNode? said = null) => _states[instanceId] = new CertificateRenewalState(now, problem,
            Time(said?["not_after"]) ?? _states.GetValueOrDefault(instanceId)?.NotAfter, (bool?)said?["renewable"] ?? _states.GetValueOrDefault(instanceId)?.Renewable,
            (bool?)said?["names_covered"] ?? _states.GetValueOrDefault(instanceId)?.NamesCovered);

        var (status, said) = await relay.CallAsConsoleAsync(instance, ServerRole.Admin, HttpMethod.Get, CertificateStatusEndpoint.Path, null, ct);
        if (status != 200 || said?["fingerprint"] is null)
        {
            Note(status switch
            {
                404 => "it does not say how its certificate stands; it is renewed once it runs a version that does",
                502 => Text(said?["error"]) ?? "it did not answer",
                _ => $"it answered {status} when asked about its certificate",
            }, status == 200 ? said : null);
            return;
        }
        var presented = (string)said["fingerprint"]!;
        var notAfter = Time(said["not_after"]);
        if (TrustedCertificates.Accepts(instance.Trusted, presented)) instance = registry.Saw(instanceId, presented, notAfter, at: now);
        instance = registry.Prune(instanceId, now);
        Note(null, said);

        var namesCovered = (bool?)said["names_covered"] ?? true;
        if (notAfter is not { } end || !DueNow(end, namesCovered)) return;
        if ((bool?)said["renewable"] != true)
        {
            Note($"its certificate ends {end:yyyy-MM-dd} and comes from a file or the certificate store, which is renewed where it comes from", said);
            return;
        }

        // 1. the server makes its next certificate and keeps it without serving it
        var (staged, next) = await relay.CallAsConsoleAsync(instance, ServerRole.Admin, HttpMethod.Post, ManagementCertificateEndpoints.NextPath, null, ct);
        if (staged != 200 || Text(next?["fingerprint"]) is not { } fingerprint)
        {
            Note(staged == 403 ? "this console may not renew its certificate: the server does not let it grant the administrator role" : $"it could not make its next certificate: {Text(next?["error"]) ?? staged.ToString(CultureInfo.InvariantCulture)}", said);
            return;
        }
        // 2. the console trusts it before the server presents it, so no call between the two is refused
        instance = registry.Trust(instanceId, fingerprint, Time(next!["not_after"]), now);
        // 3. the switch, over the old certificate (still on the list)
        var (switched, answer) = await relay.CallAsConsoleAsync(instance, ServerRole.Admin, HttpMethod.Post, ManagementCertificateEndpoints.SwitchPath, new { fingerprint }, ct);
        if (switched != 200)
        {
            Note($"it did not switch to its next certificate, so it keeps the old one: {Text(answer?["error"]) ?? switched.ToString(CultureInfo.InvariantCulture)}", said);
            return;
        }
        // 4. a new connection must be handed the new certificate
        if (!await PresentsAsync(instance, fingerprint, ct))
        {
            Note("it switched, but a new connection was still handed its old certificate; the console looks again at the next pass", said);
            return;
        }
        registry.Saw(instanceId, fingerprint, Time(answer?["not_after"]) ?? Time(next["not_after"]), renewed: true, at: now);
        log.LogInformation("Renewed the certificate of {Server}: {Old} -> {New}; the old one stays trusted until it ends.", instance.Name, presented, fingerprint);
        _states[instanceId] = new CertificateRenewalState(now, null, Time(answer?["not_after"]) ?? Time(next["not_after"]), true, true);
    }

    /// <summary>Whether a new connection to the server is handed the certificate <paramref name="fingerprint"/>.</summary>
    private static async Task<bool> PresentsAsync(RegisteredInstance instance, string fingerprint, CancellationToken ct)
    {
        using var http = new HttpClient(PairingClient.Pinned([fingerprint])) { Timeout = ConsoleInstances.AskTimeout };
        try
        {
            using var response = await http.GetAsync(new Uri(instance.Url, "/version"), ct);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IncompatibleServerException && !ct.IsCancellationRequested) { return false; }
    }

    /// <summary>
    /// The console's own certificate: when it is due, the next one is staged, each server is asked to add it to its list of this console, and the console
    /// switches once every server took it (or at once when it is urgent). Nothing is sent while no next certificate is staged.
    /// </summary>
    public async Task RenewOwnAsync(CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow();
        if (own.Current is not { } current) return;
        var end = new DateTimeOffset(current.NotAfter.ToUniversalTime(), TimeSpan.Zero);
        var due = own.Renewable && DueNow(end, own.CoversNames(current));
        var servers = registry.All();
        var missed = new List<string>();
        var staged = due ? own.Stage() : null;
        if (staged is not null)
            foreach (var instance in servers)
            {
                var (status, said) = await relay.CallAsConsoleAsync(instance, ServerRole.Admin, HttpMethod.Put, ManagementCertificateEndpoints.ConsolePath,
                    new { fingerprint = CertificateFingerprint.Of(staged), not_after = new DateTimeOffset(staged.NotAfter.ToUniversalTime(), TimeSpan.Zero) }, ct);
                // a server that runs a version without the call (404) has nothing to add it to; one paired by a code answers that it keeps no list of this console
                if (status is not (200 or 404)) missed.Add($"{instance.Name} ({Text(said?["error"]) ?? status.ToString(CultureInfo.InvariantCulture)})");
            }
        if (staged is null)
        {
            _states[Own] = new CertificateRenewalState(now, null, end, own.Renewable, own.CoversNames(current));
            return;
        }
        if (missed.Count > 0 && (end - now).TotalDays >= UrgentDays)
        {
            _states[Own] = new CertificateRenewalState(now, $"waiting to switch until every server has the console's next certificate; not yet: {string.Join(", ", missed)}", end, true, own.CoversNames(current));
            return;
        }
        try
        {
            var served = own.Switch(CertificateFingerprint.Of(staged));
            log.LogInformation("Renewed this console's certificate: {Old} -> {New}.", current.Thumbprint, served.Thumbprint);
            _states[Own] = new CertificateRenewalState(now, missed.Count > 0 ? $"switched while these servers did not have it yet: {string.Join(", ", missed)}" : null,
                new DateTimeOffset(served.NotAfter.ToUniversalTime(), TimeSpan.Zero), true, true);
        }
        catch (CertificateSwitchException ex)
        {
            _states[Own] = new CertificateRenewalState(now, ex.Message, end, true, own.CoversNames(current));
        }
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static DateTimeOffset? Time(JsonNode? node) =>
        Text(node) is { } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var when) ? when : null;
}
