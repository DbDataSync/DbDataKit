using DbDataKit.Web.Trust;

namespace DbDataKit.Web.Tests;

/// <summary>
/// An ODBC proxy's entry in the console's <c>instances.yaml</c>: the Flight listener its join told is kept as <c>flight:</c>, on the host the console calls
/// the proxy at when the listener names every address, and the entry is the proxy the published policy lists. A server of another kind keeps none.
/// </summary>
public sealed class InstanceRegistryProxyTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("dbdatakit-registry-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static JoinedServer Joined(string id, string name, string product, string? flight) =>
        new(id, name, product, new Uri("https://winsrv01.example.com:7880/"), "def", [], ServerRole.Admin, "windows", "token-1", "user-7", DateTimeOffset.UtcNow)
        {
            TrustDomain = DbDataKit.Trust.LocalSuiteIssuer.TestDomain,
            Listeners = flight is null ? null : new Dictionary<string, string[]> { [DbDataKit.Trust.JoinedProxy.FlightListenSetting] = [flight] },
        };

    [Fact]
    public void A_proxys_flight_listener_is_kept_and_listed_as_the_proxy_the_policy_publishes()
    {
        var path = Path.Combine(_directory, "instances.yaml");
        var registry = new InstanceRegistry(path);
        registry.Add(Joined("proxy-x32-1", "winsrv01-x32", "proxy-x32", "https://0.0.0.0:7886"));
        registry.Add(Joined("runner-1", "night", "runner", "https://0.0.0.0:7886"));
        registry.Add(Joined("proxy-x64-1", "winsrv01", "proxy-x64", null));

        Assert.Contains("winsrv01.example.com:7886", File.ReadAllText(path), StringComparison.Ordinal);
        var read = new InstanceRegistry(path);
        Assert.Equal(new DbDataKit.Trust.JoinedProxy("winsrv01-x32", "proxy-x32-1", "windows", new Uri("https://winsrv01.example.com:7886")), read.Find("proxy-x32-1")!.AsProxy());
        // a server of another kind keeps no Flight listener; a proxy whose join told none is not listed for callers
        Assert.Null(read.Find("runner-1")!.Flight);
        Assert.Null(read.Find("proxy-x64-1")!.AsProxy());
        // a later generation keeps the Flight listener
        read.SetGeneration("proxy-x32-1", 5);
        Assert.NotNull(new InstanceRegistry(path).Find("proxy-x32-1")!.Flight);
    }
}
