using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DbDataGateway.Server.Management;
using DbDataGateway.Tests.Support;
using DbDataKit.Hosting.Startup;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.Logging;

namespace DbDataGateway.Tests.Hosting;

/// <summary>The listener that answers the console's callback during a join writes its entries through the Gateway's own loggers.</summary>
public sealed class JoinCallbackListenerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dbdatagateway-join-listener-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public async Task The_join_callback_listener_writes_its_entries_through_the_gateways_loggers()
    {
        var capture = new CaptureLoggerProvider();
        using var loggers = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Information).AddProvider(capture));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = new CertificateRequest("CN=gateway-test", key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        var trust = new SuiteTrustFolder(SuiteTrustFolder.In(_dir), new FileSuiteKeys(Path.Combine(_dir, "key.pem")));

        var callback = GatewayManagementHost.CallbackListener([ListenUrl.Parse("https://127.0.0.1:0")], certificate, trust, new PendingJoins(), loggers);
        await using (callback)
        {
            await callback.StartAsync(TestContext.Current.CancellationToken);
            await callback.StopAsync(TestContext.Current.CancellationToken);
        }

        Assert.Contains(capture.Lines, l => l.Category == "Microsoft.Hosting.Lifetime" && l.Text.StartsWith("Now listening on: https://127.0.0.1:", StringComparison.Ordinal));
    }
}
