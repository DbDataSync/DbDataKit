using DbDataKit.Hosting.Startup;

namespace DbDataKit.Host.Front.Tests;

/// <summary>The front's routes for a machine's settings: each published port of a service, forwarded to that listener where the platform puts it.</summary>
public sealed class FrontRoutesTests
{
    private const string Digest = "sha256:0a0e20d12b84b081fb737fddb92d8d205edce9ac2dc62796d2aab30f03804498";

    [Fact]
    public void Each_published_port_is_a_route_to_its_listener_and_flight_sql_is_grpc()
    {
        var settings = new HostSettings("vm", @"C:\ProgramData\DbDataKit", [
            new HostedService(SuiteServices.Console, Digest, [7800]),
            new HostedService(SuiteServices.Gateway, Digest, [7820, 7821, 7822]),
            new HostedService(SuiteServices.Runner, Digest, [7840]),
        ]);
        var routes = FrontRoutes.Of(settings, (_, listener) => new Uri($"https://10.78.70.2:{listener.Port}/"));

        Assert.Equal(
            ["console web 7800 False", "gateway public 7820 False", "gateway flight 7821 True", "gateway management 7822 False", "runner management 7840 False"],
            routes.Select(r => $"{r.Service} {r.Listener} {r.Port} {r.Grpc}"));
        // the console pins each management listener's own certificate, so the front passes those connections through unopened
        Assert.Equal([7822, 7840], routes.Where(r => r.Tunnel).Select(r => r.Port));
        Assert.All(routes, r => Assert.Equal(new Uri($"https://10.78.70.2:{r.Port}/"), r.Destination));
    }

    [Fact]
    public void A_published_port_that_is_no_listener_of_the_front_is_refused_naming_it()
    {
        var settings = new HostSettings("vm", @"C:\ProgramData\DbDataKit", [new HostedService(SuiteServices.Gateway, Digest, [7820, 7825])]);
        var refusal = Assert.Throws<FrontException>(() => FrontRoutes.Of(settings, (_, l) => new Uri($"https://127.0.0.1:{l.Port}/")));
        Assert.Contains("`services.gateway.publish` names 7825, which is not a listener the front serves; the gateway's are 7820 (public), 7821 (flight), 7822 (management).", refusal.Message);
    }
}
