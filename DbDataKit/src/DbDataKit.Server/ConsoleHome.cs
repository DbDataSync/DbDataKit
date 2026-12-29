using System.Net.Security;
using System.Text.Json.Nodes;
using DbDataKit.Identity;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using DbDataKit.State;
using DbDataKit.State.Api;
using DbDataKit.Web;
using DbDataKit.Web.Auth;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Server;

/// <summary>What one pass over a joined server did about the console's identity home.</summary>
/// <param name="Done">True when nothing is left to do on this server: the home is set up (here or at another Gateway), or the server is not a Gateway.</param>
/// <param name="Problem">Why the pass could not finish, in words for the log and the audit; null when it finished.</param>
public sealed record HomeSetup(bool Done, string? Problem)
{
    public static HomeSetup Finished { get; } = new(true, null);
}

/// <summary>
/// The identity home the console signs people in through: the identity module of the first Gateway that joins it. When a Gateway joins and the console has no home yet, the console asks the
/// Gateway where its home is (<c>GET /api/v1/identity/home</c>), registers itself there as a confidential client whose redirect address is this console's callback, keeps the client's secret in
/// its own secret store and records the rest in its state. From then on the sign-in screen offers the home, and the console reaches the home at the Gateway's address on the network the two
/// share while people's browsers are sent to the home's own address. Each later pass over the same Gateway takes up a change of the home's address or certificate.
/// Design: Shared/src/DbDataKit.Identity/README.md#how-a-console-signs-people-in
/// </summary>
public sealed class ConsoleHome(FederatedUsers federated, ConsoleRelay relay, ConsoleInstances instances, EncryptedFileSecretStore secrets, ConsoleSettings settings, AuditLog audit, ILogger<ConsoleHome> log,
    ConsoleOutboundParts? outbound = null)
{
    /// <summary>The secret that holds the client secret the home gave this console.</summary>
    public const string ClientSecret = "dbdatakit:server:identity-home:client-secret";

    /// <summary>The audit verb of the home being set up.</summary>
    public const string SetUpVerb = "server.identity_home";

    /// <summary>The name the console is registered under at the home, as people read it at sign-in.</summary>
    public const string ClientName = "DbDataKit console";

    private readonly object _gate = new();
    private (HomeRecord Record, OpenIdClient Client)? _current;
    private bool _loaded;

    /// <summary>The home, or null while no Gateway set one up.</summary>
    public HomeRecord? Record => Load()?.Record;

    /// <summary>The relying party of the home, or null while there is none.</summary>
    public OpenIdClient? Client => Load()?.Client;

    private (HomeRecord Record, OpenIdClient Client)? Load()
    {
        lock (_gate)
        {
            if (_loaded) return _current;
            _loaded = true;
            if (federated.Home() is not { } record) return _current = null;
            using var held = secrets.TryResolveAsync(SecretRef.Parse("secret:" + ClientSecret)).AsTask().GetAwaiter().GetResult();
            if (held is null)
            {
                log.LogWarning("The console's identity home is recorded but its client secret {Secret} is not in the console's secret store: nobody can sign in through the home until the console registers there again, which it tries at once.", ClientSecret);
                return _current = null;
            }
            return _current = (record, ClientFor(record, held.RevealString()));
        }
    }

    /// <summary>Records <paramref name="record"/> as the home, with the secret the home gave the console, and signs people in through it from now on.</summary>
    public async Task UseAsync(HomeRecord record, string clientSecret, CancellationToken ct = default)
    {
        await secrets.SetAsync(SecretName.Parse(ClientSecret), SecretValue.From(clientSecret), ct);
        federated.SetHome(record);
        lock (_gate)
        {
            _current = (record, ClientFor(record, clientSecret));
            _loaded = true;
        }
    }

    /// <summary>
    /// Forgets the home when <paramref name="serverId"/> is its Gateway, which the console no longer manages: nobody signs in through it any more, the sessions it signed in end, and the next
    /// Gateway that joins sets a home up again.
    /// </summary>
    public async Task ForgetAsync(string serverId, CancellationToken ct = default)
    {
        if (Record?.Server != serverId) return;
        federated.ClearHome();
        await secrets.DeleteAsync(SecretName.Parse(ClientSecret), ct);
        lock (_gate)
        {
            _current = null;
            _loaded = true;
        }
        audit.Record(new AuditEvent("console", "console", SetUpVerb, AuditEvent.Ok, TargetKind: "server", TargetId: serverId,
            Detail: System.Text.Json.JsonSerializer.Serialize(new { what = "forgotten" })));
        log.LogInformation("The console signs nobody in through the identity home of {Server} any more: the server was forgotten.", serverId);
    }

    /// <summary>
    /// The relying party for <paramref name="record"/>: the browser is sent to the issuer, and the console's own calls to the issuer's address go to <see cref="HomeRecord.Address"/>, where the home
    /// presents the certificate the record names.
    /// </summary>
    public OpenIdClient ClientFor(HomeRecord record, string clientSecret)
    {
        var options = new OpenIdClientOptions(record.Issuer.AbsoluteUri, record.ClientId, clientSecret, new Uri(settings.Public, ConsoleFederation.CallbackPath).AbsoluteUri, new Uri(settings.Public, "/").AbsoluteUri);
        // the home's address is on the console's outbound list without being listed, and every call to it goes through the gate
        if (outbound is not null && DbDataKit.Outbound.OutboundDestination.FromUri(record.Address) is { } home) outbound.Gate.Reset(ConsoleOutbound.IdentityHomeReason, [home]);
        // a home that does not answer must not hold a request for the default 100 seconds
        return new OpenIdClient(options, new HttpClient(new BackChannel(record, outbound?.Gate)) { Timeout = TimeSpan.FromSeconds(10) });
    }

    /// <summary>
    /// Sets the home up at <paramref name="instance"/> when it is a Gateway and the console has none, or takes up a change of its address when it is the console's home. A Gateway that is not the
    /// console's home is left alone: the console signs people in through one home.
    /// </summary>
    public async Task<HomeSetup> EnsureAsync(RegisteredInstance instance, CancellationToken ct = default)
    {
        // the recorded home's Gateway stays the home even when its client secret is gone: the console then registers there again
        if (federated.Home() is { } recorded && recorded.Server != instance.InstanceId) return HomeSetup.Finished;
        var current = Record;
        var status = await instances.StatusAsync(instance, ct);
        if (!status.Reachable) return new HomeSetup(false, $"{instance.Name} {status.Problem ?? "did not answer"}");
        if (status.Product != ServerProducts.Gateway) return HomeSetup.Finished;

        var (asked, where) = await relay.CallAsConsoleAsync(instance, ServerRole.Admin, HttpMethod.Get, "/api/v1/identity/home", null, ct);
        // a Gateway that serves no https serves no home: there is nothing to set up there
        if (asked == 404 && current is null) return HomeSetup.Finished;
        if (asked != 200 || where is null) return Failed(instance, Said(instance, asked, where, "GET /api/v1/identity/home"));
        if (!Uri.TryCreate((string?)where["issuer"], UriKind.Absolute, out var issuer) || where["port"]?.GetValue<int>() is not { } port)
            return Failed(instance, $"{instance.Name} answered GET /api/v1/identity/home without an issuer and a port.");
        var address = new UriBuilder(issuer) { Host = instance.Url.Host, Port = port }.Uri;
        var certificate = (string?)where["certificate_fingerprint"];

        if (current is not null)
        {
            if (current.Issuer == issuer && current.Address == address && current.CertificateFingerprint == certificate) return HomeSetup.Finished;
            var moved = current with { Issuer = issuer, Address = address, CertificateFingerprint = certificate };
            using var held = await secrets.TryResolveAsync(SecretRef.Parse("secret:" + ClientSecret), ct);
            if (held is null) return Failed(instance, $"the client secret {ClientSecret} is not in the console's secret store");
            await UseAsync(moved, held.RevealString(), ct);
            Note(instance, moved, "moved");
            return HomeSetup.Finished;
        }

        var callback = new Uri(settings.Public, ConsoleFederation.CallbackPath).AbsoluteUri;
        var (made, client) = await relay.CallAsConsoleAsync(instance, ServerRole.Admin, HttpMethod.Post, "/api/v1/identity/clients",
            new { name = ClientName, redirect_uris = new[] { callback }, logout_redirect_uris = new[] { new Uri(settings.Public, "/").AbsoluteUri }, @public = false }, ct);
        if (made != 200 || (string?)client?["id"] is not { Length: > 0 } clientId || (string?)client?["secret"] is not { Length: > 0 } secret)
            return Failed(instance, Said(instance, made, client, "POST /api/v1/identity/clients"));
        var record = new HomeRecord(instance.InstanceId, issuer, address, certificate, clientId);
        await UseAsync(record, secret, ct);
        Note(instance, record, "set up");
        log.LogInformation("The console signs people in through the identity home of {Server} at {Issuer} now, as its client {Client}.", instance.Name, issuer, clientId);
        return HomeSetup.Finished;
    }

    private HomeSetup Failed(RegisteredInstance instance, string problem)
    {
        log.LogInformation("The console's identity home is not set up at {Server} yet: {Problem}", instance.Name, problem);
        return new HomeSetup(false, problem);
    }

    private static string Said(RegisteredInstance instance, int status, JsonNode? body, string call) =>
        $"{instance.Name} answered {status} to {call}" + ((string?)body?["error"] is { } error ? $": {error}" : "");

    private void Note(RegisteredInstance instance, HomeRecord record, string what) =>
        audit.Record(new AuditEvent("console", "console", SetUpVerb, AuditEvent.Ok, TargetKind: "server", TargetId: instance.InstanceId,
            Detail: System.Text.Json.JsonSerializer.Serialize(new { server = instance.Name, what, issuer = record.Issuer.AbsoluteUri, address = record.Address.AbsoluteUri, client = record.ClientId })));

    /// <summary>The console's own calls to the home: a request for the issuer's address goes to the home's address on the network the console and the Gateway share, where the home presents the recorded certificate.</summary>
    private sealed class BackChannel(HomeRecord record, DbDataKit.Outbound.OutboundGate? gate) : DelegatingHandler(Inner(record.CertificateFingerprint, gate))
    {
        private static SocketsHttpHandler Inner(string? fingerprint, DbDataKit.Outbound.OutboundGate? gate) => gate?.CreateHttpHandler(ConsoleOutbound.IdentityHomeOperation, Pinned(fingerprint)) ?? Pinned(fingerprint);

        private static SocketsHttpHandler Pinned(string? fingerprint) => new()
        {
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                    fingerprint is null ? errors == SslPolicyErrors.None : certificate is not null && DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(certificate) == fingerprint,
            },
        };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri is { } uri && Uri.Compare(uri, record.Issuer, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0)
                request.RequestUri = new UriBuilder(uri) { Scheme = record.Address.Scheme, Host = record.Address.Host, Port = record.Address.Port }.Uri;
            return base.SendAsync(request, cancellationToken);
        }
    }
}
