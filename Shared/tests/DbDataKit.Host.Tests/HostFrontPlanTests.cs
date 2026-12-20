using System.Security.Cryptography;
using DbDataKit.Hosting.Startup;
using DbDataKit.Secrets.Store;

namespace DbDataKit.Host.Tests;

/// <summary>The front plan the host in the VM gives the host on Windows: the services, their ports and the header keys, never a service's own key.</summary>
public sealed class HostFrontPlanTests
{
    private const string Digest = "sha256:0a0e20d12b84b081fb737fddb92d8d205edce9ac2dc62796d2aab30f03804498";

    [Fact]
    public void The_plan_carries_each_service_s_ports_and_header_keys_and_reads_back_as_the_front_s_settings()
    {
        var gateway = RandomNumberGenerator.GetBytes(32);
        var gatewayNext = RandomNumberGenerator.GetBytes(32);
        var console = RandomNumberGenerator.GetBytes(32);
        var inner = new HostSettings("/var/run/docker.sock", "/etc/dbdatakit",
            [new HostedService(SuiteServices.Console, Digest, [7800]), new HostedService(SuiteServices.Gateway, Digest, [7820, 7821])]);

        var json = HostFrontPlan.Of(inner, s => s == "gateway" ? gateway : console, s => s == "gateway" ? gatewayNext : null).ToJson();
        Assert.StartsWith("""{"schema":"front-plan/1","services":[""", json);
        Assert.DoesNotContain(Convert.ToBase64String(gateway), json);

        var plan = HostFrontPlan.Parse(json);
        Assert.Equal([HostFrontHeader.KeyFrom(gateway), HostFrontHeader.KeyFrom(gatewayNext)], plan.KeysOf("gateway"));
        Assert.Equal([HostFrontHeader.KeyFrom(console)], plan.KeysOf("console"));
        Assert.Empty(plan.KeysOf("runner"));

        var windows = new HostSettings(HostSettings.VmPlatform, @"C:\ProgramData\DbDataKit", []) { Front = [new HostFrontName("suite.example.com", "CN=suite.example.com")] };
        var settings = plan.Settings(windows);
        Assert.Equal(["console", "gateway"], settings.Services.Select(s => s.Name));
        Assert.Equal([7820, 7821], settings.Services[1].Publish);
        Assert.Equal(windows.Front, settings.Front);
    }

    [Fact]
    public void An_answer_that_is_not_a_plan_is_refused()
    {
        Assert.StartsWith("The host in the VM answered `front show` with what is not its plan",
            Assert.Throws<HostSettingsException>(() => HostFrontPlan.Parse("dbdatakit: no such command")).Message);
        Assert.Contains("a plan of `front-plan/2`, and this host reads `front-plan/1`",
            Assert.Throws<HostSettingsException>(() => HostFrontPlan.Parse("""{"schema":"front-plan/2","services":[]}""")).Message);
        Assert.Contains("a plan that names no services",
            Assert.Throws<HostSettingsException>(() => HostFrontPlan.Parse("""{"schema":"front-plan/1","services":[{"service":"mail","publish":[1],"key":"AA==","other":null}]}""")).Message);
    }
}
