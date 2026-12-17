using System.Net;
using DbDataKit.Hosting;
using DbDataKit.Hosting.Certificates;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Server.Tests;

/// <summary>
/// A server a console can pair with, as small as one can be and still be the real thing at the edges: Kestrel over HTTPS with a certificate of its own, the shared pairing and key-rotation endpoints, the
/// management API version header, and the shared host's <c>/health</c> and <c>/version</c>. What the console does with it is what it would do with a Build, Sync or Gateway server.
/// </summary>
internal sealed class PairableServer : IAsyncDisposable
{
    public const string InstanceId = "fake-instance-1";
    private readonly WebApplication app;

    public Uri Url { get; }
    public string Directory { get; }
    public string Fingerprint { get; }
    public PairedClientsFile Clients { get; }
    public PairingCodes Codes { get; }

    /// <summary>The management certificate the server serves and a console renews; null when it keeps one certificate for its life.</summary>
    public ManagementCertificate? Management { get; private init; }

    private PairableServer(WebApplication app, Uri url, string directory, string fingerprint)
    {
        (this.app, Url, Directory, Fingerprint) = (app, url, directory, fingerprint);
        Clients = new PairedClientsFile(Path.Combine(directory, "server.yaml"));
        Codes = new PairingCodes(Path.Combine(directory, "pairing-codes.json"));
    }

    /// <param name="management">
    /// Makes the server's management certificate from its directory, served at each handshake, with the calls a console renews it with
    /// (<see cref="ManagementCertificateEndpoints"/>) and <paramref name="consoles"/> as its list of the consoles it joined; null: one certificate for its life.
    /// </param>
    public static async Task<PairableServer> StartAsync(int port = 0, string? directory = null, string product = "fake-server", string instanceId = InstanceId, Action<WebApplication, PairingCodes, PairedClientsFile>? map = null, IReadOnlyList<string>? loosened = null,
        Func<string, ManagementCertificate>? management = null, JoinedConsoles? consoles = null)
    {
        directory ??= System.IO.Directory.CreateTempSubdirectory("ddk-pairable").FullName;
        var managed = management?.Invoke(directory);
        var certificate = managed is not null ? managed.Current ?? managed.Load(renewWhenDue: false)
            : DirectoryCertificate.Load(directory, () => new DbDataKit.Secrets.Store.EncryptedFileSecretStore(DbDataKit.Secrets.Store.SecretKeys.StoreDirectory(directory), DbDataKit.Secrets.Store.SecretKeys.Open(directory)));
        var fingerprint = PairingProof.CertificateFingerprint(certificate);
        var clients = new PairedClientsFile(Path.Combine(directory, "server.yaml"));
        var codes = new PairingCodes(Path.Combine(directory, "pairing-codes.json"));

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.UseDbDataHost(host =>
        {
            host.Product = product;
            host.Version = "9.9.9";
            foreach (var setting in loosened ?? []) host.Loosened.Add(setting);
        });
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, port, listen =>
        {
            if (managed is not null) listen.UseHttps(managed.Served);
            else listen.UseHttps(certificate);
        }));
        var app = builder.Build();
        app.UseManagementApiVersion();
        app.UseDbDataPipeline();
        app.MapDbDataEndpoints();
        app.MapPairing(managed is not null ? new PairingService(instanceId, () => PairingProof.CertificateFingerprint(managed.Current!), clients, codes) : new PairingService(instanceId, fingerprint, clients, codes));
        app.MapKeyRotation(new KeyRotationService(instanceId, clients, new MemoryReplayCache()));

        // A management API behind the token check, as a real server has: /api/echo says who is calling and what they sent, /api/admin-only needs the admin role.
        var validator = new ConsoleTokenValidator(instanceId, clients, new MemoryReplayCache());
        app.UseWebSockets();
        app.UseManagementAuthentication(validator);
        app.UseManagementAuthentication(validator, prefix: "/hubs/");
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
        if (managed is not null) app.MapManagementCertificate(managed, consoles);
        map?.Invoke(app, codes, clients);
        await app.StartAsync();
        return new PairableServer(app, new Uri(app.Urls.First().Replace("[::1]", "127.0.0.1")), directory, fingerprint) { Management = managed };
    }

    /// <summary>A single-use code, as <c>server pair</c> prints it; the client it pairs may grant at most viewer.</summary>
    public string NewCode() => Codes.Create(ServerRoles.Close(ServerRole.Viewer)).Code;

    /// <summary>A single-use code for a client that may grant more.</summary>
    public string NewCodeWith(ServerRole ceiling) => Codes.Create(ServerRoles.Close(ceiling)).Code;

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
