using DbDataKit.Server;
using DbDataRunner.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The relay's table for a Runner (<see cref="ServerProducts.RunnerRoutes"/>) against the routes a real Runner maps: every route of the runner's API is either in the table or named here with why a
/// console does not pass it, and every row of the table is a route the runner maps. A route a screen calls that the table leaves out is refused by the console (403) whoever signed in, which a browser
/// story with a faked relay never sees.
/// </summary>
public sealed class RunnerRelayTableTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-runner-relay-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication runner = null!;

    /// <summary>The routes of the Runner's API a console does not relay, each with why.</summary>
    private static readonly Dictionary<(string Method, string Route), string> NotRelayed = new()
    {
        [("GET", "/api/v1/tasks/{package}/{channel}/{task}/checkpoints/{name}")] = "one checkpoint as it stands, which a product reads when it schedules the task again; the screens read the list of checkpoints and a checkpoint's history",
        [("POST", "/api/v1/tasks/{package}/{channel}/{task}/checkpoints/{name}/set")] = "a product's own recovery action on one checkpoint item; a screen goes back with rewind",
        [("POST", "/api/v1/tasks/{package}/{channel}/{task}/work")] = "how a product hands an item to a run of its task that is up already",
        [("POST", "/api/v1/tasks/{package}/{channel}/{task}/decisions")] = "a product's report of its scheduling decisions; the screens read them",
        [("GET", "/api/v1/tasks/{package}/{channel}/{task}/steps/{name}/payloads/{id:guid}")] = "the console reads the answer of a database's shape itself, as the person (ConsoleCatalogRead), not through the relay",
        [("POST", "/api/v1/runs/{id:guid}/cancel")] = "no screen of the console stops a run",
        [("GET", "/api/v1/trust")] = "the console reads it as itself to trust its own publisher key (ConsoleTrust); the Publishing card reads the integration kind",
        [("GET", "/api/v1/secrets")] = "the names in the runner's own store; the screens read secrets/overview, which never lists a value either",
        [("DELETE", "/api/v1/secrets/{name}")] = "no screen of the console removes a login from the runner's store",
        [("PUT", "/api/v1/group/key")] = "the console hands the group's key itself, as the signed-in administrator, when it joins an instance (ConsoleGroupKeys)",
        [("POST", "/api/v1/group/key/send")] = "the console takes the group's key itself (group-key take, ConsoleGroupKeys): the key goes to the console's store and never to a browser",
        [("DELETE", "/api/v1/connection-copies/{name}")] = "no screen of the console removes a connection it handed over",
        [("GET", "/api/v1/config/copy")] = "the console reads the runner's local copy of its configuration itself, as itself (ConsoleConfigDistribution)",
        [("PUT", "/api/v1/config/copy")] = "the console puts its part of the configuration on the runner itself, as itself (ConsoleConfigDistribution); a person changes the file in the console's repository",
        [("GET", "/api/v1/gateways")] = "the pairing with a gateway is made by the console's own operation (ServerAreaOperations), not through the relay",
        [("POST", "/api/v1/gateways")] = "the pairing with a gateway is made by the console's own operation (ServerAreaOperations), not through the relay",
        [("DELETE", "/api/v1/gateways/{name}")] = "the pairing with a gateway is made by the console's own operation (ServerAreaOperations), not through the relay",
        [("GET", "/api/v1/metadata/channels")] = "the console asks it itself, as the person, when it reads a database's shape for a Workspace draft (ConsoleCatalogRead)",
        [("POST", "/api/v1/metadata/{channel}/{task}")] = "the console starts the built-in task itself, as the person, when it reads a database's shape for a Workspace draft (ConsoleCatalogRead)",
        [("POST", "/api/v1/trust/policy")] = "the console pushes the signed policy itself, as the console (ConsoleTrustUpkeep); the runner checks the policy's own signature",
        [("GET", "/api/v1/recovery")] = "the console reads it itself, as the signed-in administrator, for the Restore page (ConsoleRecovery), not through the relay",
        [("POST", "/api/v1/certificate/next")] = "the console renews the server's certificate itself (ConsoleCertificateRenewal), as the console, over the link the old certificate secures; no screen calls it",
        [("POST", "/api/v1/certificate/switch")] = "the console renews the server's certificate itself (ConsoleCertificateRenewal), as the console, over the link the old certificate secures; no screen calls it",
        [("PUT", "/api/v1/certificate/console")] = "the console renews the server's certificate itself (ConsoleCertificateRenewal), as the console, over the link the old certificate secures; no screen calls it",
    };

    /// <summary>The Runner's operations: the console lists and runs them itself, for its agents, as the person a call names (ConsoleServerOperations), never through the relay.</summary>
    private static bool IsOperation(string route) => route.StartsWith("/api/v1/operations", StringComparison.Ordinal);

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(directory);
        // the runner's state on the database of its directory, as the console's tests keep every server's
        runner = RunnerServer.Build(new RunnerSettings(directory, new Uri("https://127.0.0.1:0")) { State = TestFolderStates.For(directory).ResolvedSettings }, RunnerServer.Certificate(directory), _ => { });
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await runner.DisposeAsync();
        TestFolders.Delete(directory);
    }

    /// <summary>Each route of the runner's API under <c>/api/v1/</c>, with its method, as the runner maps it.</summary>
    private List<(string Method, string Route)> Mapped() =>
        [.. ((IEndpointRouteBuilder)runner).DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } raw && raw.TrimStart('/').StartsWith("api/v1/", StringComparison.Ordinal))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"]).Select(m => (m, "/" + e.RoutePattern.RawText!.TrimStart('/'))))
            .Distinct()];

    /// <summary>
    /// The paths of the route with a value in each of its parameters, the shape the relay's table takes for that parameter. A parameter the runner takes a fixed set of words for (<c>{act}</c>) gives a
    /// path for each word, and the route is relayed only when each of them is.
    /// </summary>
    private static IEnumerable<string> Samples(string route)
    {
        var acts = route.Contains("{act}", StringComparison.Ordinal) ? Acts : [""];
        return acts.Select(act => System.Text.RegularExpressions.Regex.Replace(route.TrimStart('/'), @"\{\*{0,2}([A-Za-z0-9_]+)(:[^}]*)?\??\}", m => m.Groups[1].Value switch
        {
            "package" => "orders",
            "channel" => "dev",
            "task" => "load",
            "name" => "watermark",
            "act" => act,
            "version" => "1",
            "slot" => "source",
            "divergence" => "1",
            "keyId" => "0123456789abcdef",
            "id" => "6f1c0f1e-1111-4222-8333-444455556666",
            "sha256" or "sha" => new string('a', 64),
            var other => throw new InvalidOperationException($"The Runner route {route} has a parameter {{{other}}} this test gives no value: add one."),
        }));
    }

    /// <summary>What a package's life cycle call takes after its name.</summary>
    private static readonly string[] Acts = ["activate", "switch", "rollback", "retire"];

    private static bool Relayed((string Method, string Route) r) => Samples(r.Route).All(p => ServerProducts.RunnerRouteOf(r.Method, p) is not null);

    private static bool Refused((string Method, string Route) r) => Samples(r.Route).All(p => ServerProducts.RunnerRouteOf(r.Method, p) is null);

    [Fact]
    public void Every_route_of_the_Runner_is_relayed_or_named_as_not_relayed()
    {
        var mapped = Mapped();
        Assert.NotEmpty(mapped);
        var missing = mapped
            .Where(r => !NotRelayed.ContainsKey(r) && !IsOperation(r.Route))
            .Where(r => !Relayed(r))
            .Select(r => $"{r.Method} {r.Route}").ToList();
        Assert.True(missing.Count == 0, "The console's relay does not pass these routes of the Runner; add each to ServerProducts.RunnerRoutes with the role the runner asks, or name it in NotRelayed with why: " + string.Join(", ", missing));
        // the routes named as not relayed are refused at the relay and are routes the runner maps
        Assert.All(NotRelayed.Keys, r => Assert.True(Refused(r), $"{r.Method} {r.Route} is named as not relayed, and the table passes it"));
        Assert.All(NotRelayed.Keys, r => Assert.Contains(r, mapped));
        // the operations are refused at the relay, whoever signed in
        var operations = mapped.Where(r => IsOperation(r.Route)).ToList();
        Assert.NotEmpty(operations);
        Assert.All(operations, r => Assert.True(Refused(r) && Samples(r.Route).All(p => !ServerProducts.Relayable(ServerProducts.Runner, r.Method, p)), $"{r.Method} {r.Route} is an operation, and the relay passes it"));
    }

    [Fact]
    public void Every_row_of_the_relay_table_is_a_route_the_Runner_maps()
    {
        var mapped = Mapped();
        var stale = ServerProducts.RunnerRoutes
            .Where(t => !mapped.Any(m => m.Method == t.Method && Pattern(m.Route).IsMatch(PathOf(t.Pattern))))
            .Select(t => $"{t.Method} {t.Pattern}").ToList();
        Assert.True(stale.Count == 0, "The relay's table names routes the Runner does not map: " + string.Join(", ", stale));
    }

    /// <summary>A path of a row of the relay's table, with a value in each of its parameters.</summary>
    private static string PathOf(string pattern) =>
        "/" + pattern.Replace("{name}", "orders").Replace("{secret}", "dbdatakit:sync:connection:erp:run").Replace("{sha}", new string('a', 64)).Replace("{id}", "6f1c0f1e-1111-4222-8333-444455556666");

    /// <summary>A mapped route as a pattern: a parameter is one segment, a catch-all the rest of the path.</summary>
    private static System.Text.RegularExpressions.Regex Pattern(string route) =>
        new("^" + System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(route.TrimEnd('/'), @"\{\*\*?[^}]+\}", ".+"), @"\{[^}*]+\}", "[^/]+") + "/?$");
}
