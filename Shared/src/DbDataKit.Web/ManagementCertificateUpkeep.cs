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
            log.LogError(ex, "The certificate could not be checked or renewed; the one served stays in use.");
            return false;
        }
    }
}
