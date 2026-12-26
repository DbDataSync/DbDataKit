using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Hosting;
using DbDataKit.State;
using DbDataKit.Testing.Suite;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataGateway.Tests.Support;

/// <summary>A Gateway a test's console admitted: the instance id the console's tokens are for, and the group its suite certificate names.</summary>
public sealed record AdmittedGateway(string InstanceId, string Group);

/// <summary>
/// The console of the Gateway tests: one suite authority and one token key for the whole run (<see cref="TestSuiteConsole"/>). It admits a running
/// Gateway as a join does (its suite certificate in the Gateway's trust folder, the policy naming the console's key), and calls it as the console does.
/// A client the tests name (<see cref="Identity"/>) signs its tokens with the console's key under an id of its own, which is the id the Gateway
/// records as the owner of what it publishes.
/// </summary>
public static class GatewayConsole
{
    /// <summary>The group the tests' Gateways are admitted to.</summary>
    public const string Group = "main";

    /// <summary>Every role a join token gives: an administrator's and a publisher's.</summary>
    public const ServerRole Everything = ServerRole.Admin | ServerRole.Publisher;

    /// <summary>The Runner group the tests' producers belong to, which the policy lets tell the Gateways of changed data and read their lineage.</summary>
    public const string ProducerGroup = "eu";

    private static readonly TestSuiteConsole Console = Make();

    private static TestSuiteConsole Make()
    {
        var console = new TestSuiteConsole();
        console.Issuer.Rules = TrustPolicy.Read($"""
            schema: {TrustPolicy.Schema}
            rules:
              - caller: runner/{ProducerGroup}
                call: gateway/{Group}
                areas: [data, lineage]
            """, "the Gateway tests' policy");
        return console;
    }

    /// <summary>Admits a trusted suite peer of <paramref name="kind"/> and <paramref name="group"/> whose trust folder is <paramref name="folder"/>: a Runner that tells the Gateways of changed data, or one the policy does not let.</summary>
    public static Task AdmitPeerAsync(SuiteTrustFolder folder, string kind, string group, string instance) => Console.AdmitAsync(folder, kind, group, instance, ServerRole.Viewer);

    /// <summary>A client of the console named <paramref name="id"/>: its tokens are signed with the console's key, under a management key signed for that id.</summary>
    public static ConsoleIdentity Identity(string id) => Console.IdentityOf(id);

    /// <summary>The publisher key the tests' policy names: what a version is signed with.</summary>
    public static ConsoleSigningKey Publisher => Console.Publisher;

    /// <summary>
    /// Admits the Gateway <paramref name="gateway"/> runs as a join token of <paramref name="ceiling"/> does (the most the console's tokens give there),
    /// and gives the instance id its tokens are for. Admitting it again issues a certificate with the new ceiling.
    /// </summary>
    public static async Task<AdmittedGateway> AdmitAsync(WebApplication gateway, ServerRole ceiling = Everything)
    {
        var folder = gateway.Services.GetRequiredService<SuiteTrustService>().Folder;
        var options = gateway.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<GatewayOptions>>().Value;
        var instance = GatewayStoreModule.ServerIdOf(options, gateway.Services.GetRequiredService<StateDatabase>());
        await Console.AdmitAsync(folder, SuiteKinds.Gateway, Group, instance, ceiling);
        return new AdmittedGateway(instance, Group);
    }

    /// <summary>A handler for calls to an admitted Gateway, presenting the console's suite certificate; the caller disposes it.</summary>
    public static async Task<HttpMessageHandler> HandlerAsync(AdmittedGateway gateway) => await Console.HandlerAsync(SuiteKinds.Gateway, gateway.Group);
}
