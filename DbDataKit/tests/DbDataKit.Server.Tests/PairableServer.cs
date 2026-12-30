using System.Net;
using DbDataKit.Hosting;
using DbDataKit.Hosting.Certificates;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Server.Tests;

/// <summary>
/// A server a console manages, as small as one can be and still be the real thing at the edges: Kestrel over HTTPS serving its suite certificate once it
/// joined (a certificate of its own before), the token check of a real server (the console's key from the published policy, the ceiling from its own
/// certificate), the management API version header, and the shared host's <c>/health</c> and <c>/version</c>. What the console does with it is what it
/// would do with a Gateway, Runner or Workspace server.
/// </summary>
internal sealed class PairableServer : IAsyncDisposable
{
    public const string InstanceId = "fake-instance-1";
    private readonly WebApplication app;

    public Uri Url { get; }
    public string Directory { get; }
    public string Id { get; }

    /// <summary>The product the server reports.</summary>
    public string Product { get; }

    /// <summary>The server's trust folder: its suite certificate and the policy the console published to it.</summary>
    public SuiteTrustFolder Trust { get; }

    private PairableServer(WebApplication app, Uri url, string directory, string id, string product, SuiteTrustFolder trust) => (this.app, Url, Directory, Id, Product, Trust) = (app, url, directory, id, product, trust);

    /// <summary>A key store in memory, for the suite key of a server in a test.</summary>
    internal sealed class MemoryKeys : ISuiteKeyStore
    {
        private string? _pem;
        public Task<string?> ReadAsync(CancellationToken ct) => Task.FromResult(_pem);
        public Task WriteAsync(string pem, CancellationToken ct) { _pem = pem; return Task.CompletedTask; }
    }

    public static async Task<PairableServer> StartAsync(int port = 0, string? directory = null, string product = "fake-server", string instanceId = InstanceId, Action<WebApplication>? map = null, IReadOnlyList<string>? loosened = null, SuiteTrustFolder? kept = null)
    {
        directory ??= System.IO.Directory.CreateTempSubdirectory("ddk-pairable").FullName;
        var certificate = DirectoryCertificate.Load(directory, () => new DbDataKit.Secrets.Store.EncryptedFileSecretStore(DbDataKit.Secrets.Store.SecretKeys.StoreDirectory(directory), DbDataKit.Secrets.Store.SecretKeys.Open(directory)));
        var trust = kept ?? new SuiteTrustFolder(Path.Combine(directory, "trust"), new MemoryKeys());

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.UseDbDataHost(host =>
        {
            host.Product = product;
            host.Version = "9.9.9";
            foreach (var setting in loosened ?? []) host.Loosened.Add(setting);
        });
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, port, listen => listen.UseSuiteHttps(trust, new ServedCertificate(certificate))));
        // the operations a server maps read the caller's token from the request, as a real server's do
        builder.Services.AddHttpContextAccessor();
        var app = builder.Build();
        app.UseManagementApiVersion();
        app.UseDbDataPipeline();
        app.MapDbDataEndpoints();

        // A management API behind the token check, as a real server has: /api/echo says who is calling and what they sent, /api/admin-only needs the admin role.
        var validator = new ConsoleTokenValidator(instanceId, new PolicyConsoles(trust), new MemoryReplayCache());
        app.UseWebSockets();
        app.UseManagementAuthentication(validator, suite: new SuiteAccess(trust));
        app.UseManagementAuthentication(validator, prefix: "/hubs/", suite: new SuiteAccess(trust));
        // a realtime channel, as the product servers have: it says who is connected and sends back what it is sent
        app.Map("/hubs/echo", async (HttpContext context) =>
        {
            if (!context.WebSockets.IsWebSocketRequest) return Results.Json(new { subject = context.ManagementToken().SubjectId });
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            var who = context.ManagementToken().SubjectName;
            var buffer = new byte[4096];
            while (true)
            {
                var received = await socket.ReceiveAsync(buffer, context.RequestAborted);
                if (received.MessageType == System.Net.WebSockets.WebSocketMessageType.Close) break;
                var reply = System.Text.Encoding.UTF8.GetBytes($"{who}: {System.Text.Encoding.UTF8.GetString(buffer, 0, received.Count)}");
                await socket.SendAsync(reply, System.Net.WebSockets.WebSocketMessageType.Text, true, context.RequestAborted);
            }
            await socket.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
            return Results.Empty;
        });
        app.MapMethods("/api/echo", ["GET", "POST", "PUT", "DELETE"], async (HttpContext context) =>
        {
            var token = context.ManagementToken();
            using var reader = new StreamReader(context.Request.Body);
            return Results.Json(new
            {
                subject = token.SubjectId, name = token.SubjectName, client = token.Client.Name, roles = ServerRoles.Names(token.Roles),
                method = context.Request.Method, query = context.Request.QueryString.Value, body = await reader.ReadToEndAsync(), contentType = context.Request.ContentType,
            });
        });
        app.MapGet("/api/admin-only", (HttpContext context) =>
            ManagementAuthorization.Authorize(context.ManagementToken(), ServerRole.Admin).Allowed ? Results.Json(new { ok = true }) : Results.Json(new { error = "needs admin" }, statusCode: 403));
        map?.Invoke(app);
        await app.StartAsync();
        return new PairableServer(app, new Uri(app.Urls.First().Replace("[::1]", "127.0.0.1")), directory, instanceId, product, trust);
    }

    /// <summary>
    /// Joins the server to <paramref name="console"/> as a join token does: the console issues it a suite certificate of <paramref name="kind"/> and
    /// <paramref name="group"/> (the kind of its product by default) with <paramref name="ceiling"/> as the most the console may grant on it, lists it, and publishes the policy to it.
    /// </summary>
    public Task<RegisteredInstance> JoinAsync(WebApplication console, ServerRole ceiling = ServerRole.Viewer, string? name = null, string? kind = null, string? group = "main") =>
        // a server of a product that joins (dbdatakit-runner) joins as its kind (runner); any other (a fake product) as a Workspace
        TestJoins.JoinAsync(console, Trust, Url, Id, kind ?? SuiteKinds.ForProduct(Product.StartsWith("dbdatakit-", StringComparison.Ordinal) ? Product["dbdatakit-".Length..] : Product) ?? SuiteKinds.Workspace, group, ceiling, name);

    /// <summary>Hands the server the policy the console publishes now, as the console's push does.</summary>
    public async Task PublishAsync(WebApplication console) =>
        Trust.KeepPolicy(await console.Services.GetRequiredService<ConsoleSuiteTrust>().PublishAsync(null, default), "pushed");

    public async Task StopAsync()
    {
        await app.StopAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
        TestFolders.Delete(Directory);
    }
}
