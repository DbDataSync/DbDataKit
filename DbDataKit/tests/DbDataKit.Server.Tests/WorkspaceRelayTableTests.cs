using DbDataKit.Server;
using DbDataWorkspace.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The relay's table for a Workspace server (<see cref="ServerProducts.WorkspaceRoutes"/>) against the routes a real Workspace server maps: every route of the server's API is either in the table or named
/// here with why a console does not pass it, and every route of the table is one the server maps. A route a screen calls that the table leaves out is refused by the console (403) whoever signed in,
/// which a browser story with a faked relay never sees.
/// </summary>
public sealed class WorkspaceRelayTableTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-relay-table-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication workspace = null!;

    /// <summary>The routes of the Workspace server's API a console does not relay, each with why.</summary>
    private static readonly Dictionary<(string Method, string Route), string> NotRelayed = new()
    {
        [("GET", "/api/v1/info")] = "what the server is, read by the console when it pairs, not by a screen",
        [("GET", "/api/v1/config/copy")] = "the console reads the Workspace's local copy of its configuration itself, as itself (ConsoleConfigDistribution)",
        [("PUT", "/api/v1/config/copy")] = "the console puts its part of the configuration on the Workspace itself, as itself (ConsoleConfigDistribution); a person changes the file in the console's repository",
        [("GET", "/api/v1/projects/{project}")] = "one project's record; the screens read the list of projects",
        [("POST", "/api/v1/state/move")] = "moving the state database is done on the server's command line",
        [("GET", "/api/v1/recovery")] = "the console reads it itself, as the signed-in administrator, for the Restore page (ConsoleRecovery), not through the relay",
        [("POST", "/api/v1/certificate/next")] = "the console renews the server's certificate itself (ConsoleCertificateRenewal), as the console, over the link the old certificate secures; no screen calls it",
        [("POST", "/api/v1/certificate/switch")] = "the console renews the server's certificate itself (ConsoleCertificateRenewal), as the console, over the link the old certificate secures; no screen calls it",
        [("PUT", "/api/v1/certificate/console")] = "the console renews the server's certificate itself (ConsoleCertificateRenewal), as the console, over the link the old certificate secures; no screen calls it",
    };

    /// <summary>A server's operations: the console lists and runs them itself, for its agents, as the person a call names (ConsoleServerOperations), never through the relay.</summary>
    private static bool IsOperation(string route) => route.StartsWith("/api/v1/operations", StringComparison.Ordinal);

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(directory);
        workspace = TestConsole.Build(new WorkspaceSettings(directory, new Uri("https://127.0.0.1:0")), WorkspaceServer.Certificate(directory), _ => { });
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await workspace.DisposeAsync();
        TestFolders.Delete(directory);
    }

    /// <summary>Each route of the server's API under <c>/api/v1/</c>, with its method, as the server maps it.</summary>
    private List<(string Method, string Route)> Mapped() =>
        [.. ((IEndpointRouteBuilder)workspace).DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } raw && raw.StartsWith("/api/v1/", StringComparison.Ordinal))
            .SelectMany(e => (e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods ?? ["GET"]).Select(m => (m, e.RoutePattern.RawText!)))];

    /// <summary>A path of the route with a value in each of its parameters, the shape the relay's table takes for that parameter.</summary>
    private static string Sample(string route) =>
        System.Text.RegularExpressions.Regex.Replace(route.TrimStart('/'), @"\{\*{0,2}([A-Za-z0-9]+)\??\}", m => m.Groups[1].Value switch
        {
            "project" => "orders",
            "id" => "ada-draft",
            "build" => "0b0e8a54-7a8c-4a3e-9d1f-2f6f1c1b6e01",
            "sha256" => new string('a', 64),
            "sha" => "abc1234",
            "path" => "views/orders.yaml",
            "name" => "edge",
            var other => throw new InvalidOperationException($"The Workspace route {route} has a parameter {{{other}}} this test gives no value: add one."),
        });

    [Fact]
    public void Every_route_of_the_Workspace_server_is_relayed_or_named_as_not_relayed()
    {
        var mapped = Mapped();
        Assert.NotEmpty(mapped);
        var removed = DbDataKit.Authoring.Server.WorkspaceManagement.RemovedRoutes.Select(r => (r.Method, r.Route)).ToHashSet();
        var missing = mapped
            .Where(r => !removed.Contains(r) && !NotRelayed.ContainsKey(r) && !IsOperation(r.Route))   // a removed route answers 410 naming the console's call; the relay passes none of them
            .Where(r => ServerProducts.RoleNeeded(ServerProducts.Workspace, r.Method, Sample(r.Route)) is null)
            .Select(r => $"{r.Method} {r.Route}").ToList();
        Assert.True(missing.Count == 0, "The console's relay does not pass these routes of the Workspace server; add each to ServerProducts.WorkspaceRoutes with the role it needs, or name it in NotRelayed with why: " + string.Join(", ", missing));
        // the routes named as not relayed are refused at the relay and are routes the server maps
        Assert.All(NotRelayed.Keys, r => Assert.Null(ServerProducts.RoleNeeded(ServerProducts.Workspace, r.Method, Sample(r.Route))));
        Assert.All(NotRelayed.Keys, r => Assert.Contains(r, mapped));
        Assert.All(mapped.Where(r => IsOperation(r.Route)), r => Assert.Null(ServerProducts.RoleNeeded(ServerProducts.Workspace, r.Method, Sample(r.Route))));
    }

    [Fact]
    public void Every_route_of_the_relay_table_is_a_route_the_Workspace_server_maps()
    {
        var mapped = Mapped();
        var stale = ServerProducts.WorkspaceRoutes
            .Where(t => !mapped.Any(m => m.Method == t.Method && Pattern(m.Route).IsMatch(Relayed(t.Route))))
            .Select(t => $"{t.Method} {t.Route}").ToList();
        Assert.True(stale.Count == 0, "The relay's table names routes the Workspace server does not map: " + string.Join(", ", stale));
    }

    /// <summary>A path of a row of the relay's table, with a value in each of its parameters.</summary>
    private static string Relayed(string route) =>
        "/" + route.Replace("{p}", "orders").Replace("{id}", "ada-draft").Replace("{b}", "0b0e8a54-7a8c-4a3e-9d1f-2f6f1c1b6e01").Replace("{sha}", "abc1234").Replace("{name}", "edge").Replace("{path}", "views/orders.yaml");

    /// <summary>A mapped route as a pattern: a parameter is one segment, a catch-all the rest of the path.</summary>
    private static System.Text.RegularExpressions.Regex Pattern(string route) =>
        new("^" + System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(route.TrimEnd('/'), @"\{\*\*[^}]+\}", ".+"), @"\{[^}*]+\}", "[^/]+") + "/?$");
}
