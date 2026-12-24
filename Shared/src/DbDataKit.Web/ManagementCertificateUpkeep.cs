using DbDataKit.Hosting.Certificates;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Web.Trust;

/// <summary>How a listener serves a certificate that can be switched while it runs.</summary>
public static class ServedListeners
{
    /// <summary>A listener that presents what <paramref name="served"/> holds at each handshake, so a switched certificate is served without a restart.</summary>
    public static ListenOptions UseHttps(this ListenOptions listen, ServedCertificate served) =>
        listen.UseHttps(https => https.ServerCertificateSelector = (_, _) => served.Current);
}

/// <summary>
/// Runs <see cref="ManagementCertificate.Upkeep"/> at the start and then every <see cref="Interval"/>: the certificate a server serves before it holds a suite
/// certificate, and the one it keeps for a listener that people reach, is renewed when it is due, and a replaced file or store certificate is taken. A
/// failure is logged and the certificate served stays.
/// </summary>
public sealed class ManagementCertificateUpkeep(ManagementCertificate certificate, Func<bool> renewItself, ILogger log, TimeProvider? clock = null) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock ?? TimeProvider.System);
        try
        {
            do Check();
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    /// <summary>One check; true when the served certificate changed.</summary>
    public bool Check()
    {
        try { return certificate.Upkeep(renewItself()); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // recovery: the served certificate stays in use
            log.LogError(ex, "The certificate could not be checked or renewed; the one served stays in use.");
            return false;
        }
    }
}

/// <summary>
/// The description of a server's certificate on its management API (<c>GET .../certificate</c>), never its key: what the console's monitoring and a
/// server's screen show. A server of the suite presents its suite certificate, which it renews itself in the last third of its life, so
/// <c>needs_renewal</c> is true only when that renewal is late.
/// Design: docs/suite-trust.md#renewal
/// </summary>
public static class CertificateDescription
{
    /// <summary>The description of <paramref name="certificate"/> (or of none) as served by a listener in <paramref name="mode"/>.</summary>
    public static System.Text.Json.Nodes.JsonObject Describe(System.Security.Cryptography.X509Certificates.X509Certificate2? certificate, string mode, DateTimeOffset now, int renewBeforeDays)
    {
        var result = new System.Text.Json.Nodes.JsonObject { ["mode"] = mode, ["renew_before_days"] = renewBeforeDays, ["present"] = certificate is not null };
        if (certificate is null) return result;
        var notAfter = new DateTimeOffset(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero);
        var daysLeft = (int)Math.Floor((notAfter - now).TotalDays);
        result["subject"] = certificate.Subject;
        result["issuer"] = certificate.Issuer;
        result["self_signed"] = certificate.Subject == certificate.Issuer;
        result["thumbprint"] = certificate.Thumbprint;
        result["peer"] = DbDataKit.Trust.SuiteCertificates.NameOf(certificate)?.ToString();
        result["not_before"] = new DateTimeOffset(certificate.NotBefore.ToUniversalTime(), TimeSpan.Zero);
        result["not_after"] = notAfter;
        result["days_left"] = daysLeft;
        result["needs_renewal"] = daysLeft <= renewBeforeDays;
        result["names"] = new System.Text.Json.Nodes.JsonArray([.. certificate.Extensions.OfType<System.Security.Cryptography.X509Certificates.X509SubjectAlternativeNameExtension>()
            .SelectMany(e => e.EnumerateDnsNames()).Select(n => (System.Text.Json.Nodes.JsonNode)n)]);
        return result;
    }

    /// <summary>The days before its end a suite certificate is late for renewal: it renews two thirds of the way through its life.</summary>
    public static int SuiteRenewBeforeDays => (int)(DbDataKit.Trust.SuiteCredential.Lifetime.TotalDays / 3) - 1;

    /// <summary>The description of the server's suite certificate in <paramref name="folder"/>, or of the certificate it serves until it joined (<paramref name="before"/>).</summary>
    public static System.Text.Json.Nodes.JsonObject DescribeServed(DbDataKit.Trust.SuiteTrustFolder folder, System.Security.Cryptography.X509Certificates.X509Certificate2? before, DateTimeOffset now)
    {
        using var suite = folder.Certificate();
        return suite is not null ? Describe(suite, "suite", now, SuiteRenewBeforeDays) : Describe(before, "self-signed", now, SuiteRenewBeforeDays);
    }
}
