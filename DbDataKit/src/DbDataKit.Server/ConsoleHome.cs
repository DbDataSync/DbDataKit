using System.Net.Security;
using System.Text.Json.Nodes;
using DbDataKit.Identity;
using DbDataKit.Operations;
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
/// The identity home the console signs people in through: the identity module of the Gateway group that <c>identity.home</c> of <c>settings.yaml</c> names (<see cref="ConsoleIdentitySettings"/>). While it names
/// none, the Gateway that joined first is chosen and written there, so a later join never changes it. The console asks the
/// Gateway where its home is (<c>GET /api/v1/identity/home</c>), registers itself there as a confidential client whose redirect address is this console's callback, keeps the client's secret in
/// its own secret store and records the rest in its state. From then on the sign-in screen offers the home, and the console reaches the home at the Gateway's address on the network the two
/// share while people's browsers are sent to the home's own address. Each later pass over the same Gateway takes up a change of the home's address or certificate.
/// Design: Shared/src/DbDataKit.Identity/README.md#how-a-console-signs-people-in
/// </summary>
public sealed class ConsoleHome(FederatedUsers federated, ConsoleRelay relay, ConsoleInstances instances, EncryptedFileSecretStore secrets, ConsoleSettings settings, AuditLog audit, ILogger<ConsoleHome> log,
    ConsoleOutboundParts? outbound = null) : IIdentityHomeChoice, IDisposable
{
    /// <summary>The secret that holds the client secret the home gave this console.</summary>
    public const string ClientSecret = "dbdatakit:server:identity-home:client-secret";

    /// <summary>The audit verb of the home being set up.</summary>
    public const string SetUpVerb = "server.identity_home";

    /// <summary>The name the console is registered under at the home, as people read it at sign-in.</summary>
    public const string ClientName = "DbDataKit console";

    private readonly object _gate = new();
    // one change of the home at a time: the pass over the servers and a person's choice both register the console at a Gateway
    private readonly SemaphoreSlim _changes = new(1, 1);
    // Gateways that answered that they serve no home, which the first choice passes over
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _noHome = new(StringComparer.Ordinal);
    private (HomeRecord Record, OpenIdClient Client)? _current;
    private bool _loaded;

    public void Dispose() => _changes.Dispose();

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

    /// <summary>
    /// Records <paramref name="record"/> as the home, with the secret the home gave the console, and signs people in through it from now on. A record that cannot be written leaves the home and its
    /// client secret as they were, and the failure is passed on.
    /// </summary>
    public async Task UseAsync(HomeRecord record, string clientSecret, CancellationToken ct = default)
    {
        string? before;
        using (var held = await secrets.TryResolveAsync(SecretRef.Parse("secret:" + ClientSecret), ct)) before = held?.RevealString();
        await secrets.SetAsync(SecretName.Parse(ClientSecret), SecretValue.From(clientSecret), ct);
        try { federated.SetHome(record); }
        catch
        {
            await RestoreSecretAsync(before);
            throw;
        }
        lock (_gate)
        {
            _current = (record, ClientFor(record, clientSecret));
            _loaded = true;
        }
    }

    private async Task RestoreSecretAsync(string? before)
    {
        try
        {
            if (before is null) await secrets.DeleteAsync(SecretName.Parse(ClientSecret), CancellationToken.None);
            else await secrets.SetAsync(SecretName.Parse(ClientSecret), SecretValue.From(before), CancellationToken.None);
        }
        catch (Exception ex)
        {
            // recovery: the failure that led here is passed on by the caller; the log says which secret is now the wrong one
            log.LogError(ex, "The client secret {Secret} of the console's identity home could not be put back: nobody can sign in through the home until another home is chosen.", ClientSecret);
        }
    }

    /// <summary>
    /// Takes in that the console no longer manages <paramref name="serverId"/>. When it is the Gateway of the home, nobody signs in through it any more and the sessions it signed in end. When
    /// <c>identity.home</c> names it, the setting goes too, so the next Gateway that joins, or at the next start the earliest-joined one left, is chosen.
    /// </summary>
    public async Task ForgetAsync(string serverId, CancellationToken ct = default, RegisteredInstance? forgotten = null)
    {
        await _changes.WaitAsync(ct);
        try
        {
            _noHome.TryRemove(serverId, out _);
            var wasHome = federated.Home()?.Server == serverId;
            ForgetSetting(serverId, wasHome, forgotten);
            if (!wasHome) return;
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
        finally { _changes.Release(); }
    }

    private void ForgetSetting(string serverId, bool wasHome, RegisteredInstance? forgotten)
    {
        try
        {
            if (Setting is not { } named) return;
            var remaining = instances.Registry.All().Where(i => i.InstanceId != serverId).ToList();
            if (ConsoleIdentitySettings.Resolve(named, remaining).Gateway is not null) return;
            // a setting that names neither the home just forgotten nor the forgotten server is about another Gateway, which has not joined yet
            if (!wasHome && named != serverId && (forgotten is null || ConsoleIdentitySettings.Resolve(named, [forgotten]).Gateway is null)) return;
            ConsoleIdentitySettings.Write(settings.SettingsPath, null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            // recovery: the file keeps naming the Gateway; the log says how to clear it
            log.LogWarning(ex, "identity.home in {File} still names the forgotten Gateway {Server}: remove the identity section, or choose another Gateway on the Users screen", settings.SettingsPath, serverId);
        }
    }

    /// <summary>What <c>identity.home</c> names now; null when it names none.</summary>
    public string? Setting => ConsoleIdentitySettings.Load(settings.SettingsPath);

    /// <summary>The setting, the home signed in through, and the Gateways a person can choose.</summary>
    public IdentityHomeShown Show()
    {
        var servers = instances.Registry.All();
        var record = Record;
        string? named = null, problem = null;
        try
        {
            named = Setting;
            if (named is not null)
            {
                var (gateway, why) = ConsoleIdentitySettings.Resolve(named, servers);
                if (gateway is null) problem = $"identity.home names '{named}', and {why}.";
                else if (gateway.InstanceId != record?.Server) problem = $"identity.home names {gateway.Name}, and the console does not sign people in through it yet: it has not set the home up there.";
            }
        }
        // recovery: the screen shows why the setting cannot be read
        catch (InvalidOperationException ex) { problem = ex.Message; }
        return new IdentityHomeShown(named, record?.Server, record is null ? null : servers.FirstOrDefault(s => s.InstanceId == record.Server)?.Name, record?.Issuer.AbsoluteUri, problem,
            [.. servers.Where(ConsoleIdentitySettings.IsGateway).Select(g => new IdentityHomeGateway(g.InstanceId, g.Name, g.Group))]);
    }

    /// <summary>
    /// Signs people in through the home of the Gateway group <paramref name="gateway"/> names from now on: the console registers itself there first, so a Gateway that cannot take it changes
    /// nothing; then <c>identity.home</c> names it, the sessions of the old home end, and the console's client is removed from the old home. The old home's people stay as they are. When the console
    /// cannot write the setting or record the home, the setting, the home and its secret stay as they were and the new client is removed from the Gateway.
    /// </summary>
    /// <exception cref="OperationFailedException">No such Gateway, or it could not be set up there; the message says why. Nothing changed.</exception>
    public async Task<IdentityHomeChosen> ChooseAsync(string gateway, CancellationToken ct = default)
    {
        await _changes.WaitAsync(ct);
        try
        {
            var servers = instances.Registry.All();
            var (instance, why) = ConsoleIdentitySettings.Resolve(gateway, servers);
            if (instance is null) throw new OperationFailedException($"The identity home was not changed: {why}.") { Reason = OperationFailures.NotFound };
            var name = ConsoleIdentitySettings.NameFor(instance, servers);
            var recorded = federated.Home();
            if (recorded?.Server == instance.InstanceId && Record is { } same)
            {
                WriteSetting(name);
                return new IdentityHomeChosen(instance.InstanceId, instance.Name, same.Issuer.AbsoluteUri, null);
            }

            var status = await instances.StatusAsync(instance, ct);
            if (!status.Reachable) throw Refused($"{instance.Name} {status.Problem ?? "did not answer"}");
            var (home, problem) = await WhereAsync(instance, ct);
            if (home is null) throw Refused(problem ?? $"{instance.Name} serves no identity home: it serves no https.");
            var (made, secret, failed) = await RegisterAsync(instance, home.Value, ct);
            if (made is null) throw Refused(failed!);
            string? named;
            try
            {
                named = Setting;
                WriteSetting(name);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                await RemoveClientAsync(made, ct);
                throw new OperationFailedException($"The identity home was not changed: identity.home could not be written. {ex.Message}", ex);
            }
            string? warning;
            try { warning = await SwitchAsync(instance, recorded, made, secret!, ct); }
            catch (Exception ex) when (Record?.ClientId != made.ClientId)
            {
                TryRestoreSetting(named);
                await RemoveClientAsync(made, CancellationToken.None);
                if (ex is OperationCanceledException) throw;
                throw new OperationFailedException($"The identity home was not changed: the console could not record it. {ex.Message}", ex);
            }
            return new IdentityHomeChosen(instance.InstanceId, instance.Name, made.Issuer.AbsoluteUri, warning);
        }
        finally { _changes.Release(); }

        static OperationFailedException Refused(string why) => new($"The identity home was not changed: {why}");
    }

    private void WriteSetting(string name) => ConsoleIdentitySettings.Write(settings.SettingsPath, name);

    private void TryRestoreSetting(string? named)
    {
        try { ConsoleIdentitySettings.Write(settings.SettingsPath, named); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            // recovery: the failure that led here is passed on by the caller; the log says what the file should name
            log.LogWarning(ex, "identity.home of {File} could not be put back to {Named}: set it, or choose a Gateway on the Users screen", settings.SettingsPath, named ?? "nothing");
        }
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
    /// Sets the home up at <paramref name="instance"/> when it is the Gateway <c>identity.home</c> names and the console has no home there yet, or takes up a change of its address when it is the
    /// console's home. While the setting names none, the home the console already has is written there, and a console with no home chooses the Gateway that joined first, passing over one that
    /// serves no home. Another Gateway is left alone: the console signs people in through one home.
    /// </summary>
    public async Task<HomeSetup> EnsureAsync(RegisteredInstance instance, CancellationToken ct = default)
    {
        await _changes.WaitAsync(ct);
        try { return await EnsureHeldAsync(instance, ct); }
        finally { _changes.Release(); }
    }

    private async Task<HomeSetup> EnsureHeldAsync(RegisteredInstance instance, CancellationToken ct)
    {
        var servers = instances.Registry.All();
        var recorded = federated.Home();
        var named = Setting;
        if (named is null && recorded is not null && servers.FirstOrDefault(s => s.InstanceId == recorded.Server) is { } held && ConsoleIdentitySettings.IsGateway(held))
            TryWriteSetting(named = ConsoleIdentitySettings.NameFor(held, servers));

        var isHome = recorded?.Server == instance.InstanceId;
        bool chosen;
        if (named is null) chosen = recorded is null && ConsoleIdentitySettings.IsGateway(instance);
        else
        {
            var (target, why) = ConsoleIdentitySettings.Resolve(named, servers);
            chosen = target?.InstanceId == instance.InstanceId;
            if (target is null && ConsoleIdentitySettings.IsGateway(instance))
                log.LogWarning("identity.home names {Setting}, and {Problem}: the console sets up no home until it does.", named, why);
        }
        // the home stays where it is until another accepted the console, so it is followed to a new address even while the setting names another
        if (!isHome && !chosen) return HomeSetup.Finished;

        if (named is null && recorded is null)
        {
            var earlier = servers.Where(ConsoleIdentitySettings.IsGateway).OrderBy(s => s.JoinedAt ?? DateTimeOffset.MinValue).TakeWhile(s => s.InstanceId != instance.InstanceId)
                .FirstOrDefault(s => !_noHome.ContainsKey(s.InstanceId));
            if (earlier is not null) return new HomeSetup(false, $"{earlier.Name} joined before {instance.Name} and has not said yet whether it serves an identity home");
        }

        var current = Record;
        var status = await instances.StatusAsync(instance, ct);
        if (!status.Reachable) return new HomeSetup(false, $"{instance.Name} {status.Problem ?? "did not answer"}");
        if (status.Product != ServerProducts.Gateway) return HomeSetup.Finished;

        var (home, problem) = await WhereAsync(instance, ct);
        if (home is null)
        {
            // a Gateway that serves no https serves no home: there is nothing to set up there
            if (problem is not null || (isHome && current is not null)) return Failed(instance, problem ?? $"{instance.Name} answered that it serves no identity home.");
            _noHome[instance.InstanceId] = true;
            return HomeSetup.Finished;
        }

        if (isHome && current is not null)
        {
            var moved = current with { Issuer = home.Value.Issuer, Address = home.Value.Address, CertificateFingerprint = home.Value.Certificate };
            if (moved == current) return HomeSetup.Finished;
            using var kept = await secrets.TryResolveAsync(SecretRef.Parse("secret:" + ClientSecret), ct);
            if (kept is null) return Failed(instance, $"the client secret {ClientSecret} is not in the console's secret store");
            await UseAsync(moved, kept.RevealString(), ct);
            Note(instance, moved, "moved");
            return HomeSetup.Finished;
        }

        // the choice is written before the console registers, so a registration that fails is tried again at the same Gateway
        if (named is null) TryWriteSetting(ConsoleIdentitySettings.NameFor(instance, servers));
        var (record, secret, failed) = await RegisterAsync(instance, home.Value, ct);
        if (record is null) return Failed(instance, failed!);
        try { await SwitchAsync(instance, recorded, record, secret!, ct); }
        catch when (Record?.ClientId != record.ClientId)
        {
            // recovery: the client just made is taken back, so the next pass, which registers again, does not leave one behind each time
            await RemoveClientAsync(record, CancellationToken.None);
            throw;
        }
        return HomeSetup.Finished;
    }

    private void TryWriteSetting(string name)
    {
        try { WriteSetting(name); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            // recovery: the home is used all the same, and the setting is written at a later pass
            log.LogWarning(ex, "identity.home could not be written to {File}; the console signs people in through {Gateway} and writes it at a later pass", settings.SettingsPath, name);
        }
    }

    /// <summary>Where the home of <paramref name="instance"/> is. No home and no problem: the Gateway serves none.</summary>
    private async Task<((Uri Issuer, Uri Address, string? Certificate)? Home, string? Problem)> WhereAsync(RegisteredInstance instance, CancellationToken ct)
    {
        var (asked, where) = await relay.CallAsConsoleAsync(instance, ServerRole.Admin, HttpMethod.Get, "/api/v1/identity/home", null, ct);
        if (asked == 404) return (null, null);
        if (asked != 200 || where is null) return (null, Said(instance, asked, where, "GET /api/v1/identity/home"));
        if (!Uri.TryCreate((string?)where["issuer"], UriKind.Absolute, out var issuer) || where["port"]?.GetValue<int>() is not { } port)
            return (null, $"{instance.Name} answered GET /api/v1/identity/home without an issuer and a port.");
        var address = new UriBuilder(issuer) { Host = instance.Url.Host, Port = port }.Uri;
        return ((issuer, address, (string?)where["certificate_fingerprint"]), null);
    }

    /// <summary>Registers the console at the home of <paramref name="instance"/> as a confidential client whose redirect address is this console's callback.</summary>
    private async Task<(HomeRecord? Record, string? Secret, string? Problem)> RegisterAsync(RegisteredInstance instance, (Uri Issuer, Uri Address, string? Certificate) home, CancellationToken ct)
    {
        var callback = new Uri(settings.Public, ConsoleFederation.CallbackPath).AbsoluteUri;
        var (made, client) = await relay.CallAsConsoleAsync(instance, ServerRole.Admin, HttpMethod.Post, "/api/v1/identity/clients",
            new { name = ClientName, redirect_uris = new[] { callback }, logout_redirect_uris = new[] { new Uri(settings.Public, "/").AbsoluteUri }, @public = false }, ct);
        if (made != 200 || (string?)client?["id"] is not { Length: > 0 } clientId || (string?)client?["secret"] is not { Length: > 0 } secret)
            return (null, null, Said(instance, made, client, "POST /api/v1/identity/clients"));
        return (new HomeRecord(instance.InstanceId, home.Issuer, home.Address, home.Certificate, clientId), secret, null);
    }

    /// <summary>Signs people in through <paramref name="record"/> and, when the home before it was at another Gateway, removes the console's client there. Returns why that client is still there, or null.</summary>
    private async Task<string?> SwitchAsync(RegisteredInstance instance, HomeRecord? before, HomeRecord record, string secret, CancellationToken ct)
    {
        await UseAsync(record, secret, ct);
        Note(instance, record, "set up");
        log.LogInformation("The console signs people in through the identity home of {Server} at {Issuer} now, as its client {Client}.", instance.Name, record.Issuer, record.ClientId);
        return before is null || before.Server == record.Server ? null : await RemoveClientAsync(before, ct);
    }

    private async Task<string?> RemoveClientAsync(HomeRecord at, CancellationToken ct)
    {
        var gateway = instances.Registry.Find(at.Server);
        var where = gateway?.Name ?? at.Issuer.AbsoluteUri;
        var warning = $"{where} still lists this console as a sign-in client (id {at.ClientId}): remove the client {ClientName} there.";
        if (gateway is null) return warning;
        try
        {
            var (status, _) = await relay.CallAsConsoleAsync(gateway, ServerRole.Admin, HttpMethod.Delete, "/api/v1/identity/clients/" + Uri.EscapeDataString(at.ClientId), null, ct);
            if (status is 200 or 204 or 404) return null;
            log.LogWarning("The console's client {Client} could not be removed at the identity home of {Server}: it answered {Status}.", at.ClientId, where, status);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException && !ct.IsCancellationRequested)
        {
            // recovery: the old home keeps the client, which the warning tells the person to remove
            log.LogWarning(ex, "The console's client {Client} could not be removed at the identity home of {Server}.", at.ClientId, where);
        }
        return warning;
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
