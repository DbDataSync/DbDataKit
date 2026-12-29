using System.Text.Json;
using DbDataKit.Monitoring;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Server;

/// <summary>
/// The console's listener for peers: the address it listens on and, once Kestrel bound it, the port it holds (a listener asked for port 0 gets a free
/// one). The routes of joining, renewing and fetching the policy answer on it only.
/// Design: docs/suite-trust.md#the-consoles-listener-for-trusted-suite-peers
/// </summary>
public sealed class ConsolePeersListener(Uri address)
{
    public Uri Address => address;

    /// <summary>The listener as Kestrel bound it; set when the listener is configured.</summary>
    internal ListenOptions? Bound { get; set; }

    /// <summary>The port it holds: the bound one, else the one asked for.</summary>
    public int Port => Bound?.IPEndPoint?.Port is { } port and > 0 ? port : address.Port;

    /// <summary>Whether <paramref name="context"/> came in on this listener.</summary>
    public bool Serves(HttpContext context) => context.Connection.LocalPort == Port;
}

public static class ConsolePeersRoutes
{
    /// <summary>The route answers on the console's listener for peers only; on any other it is not found.</summary>
    public static RouteHandlerBuilder OnPeersListener(this RouteHandlerBuilder route, ConsolePeersListener peers) =>
        route.AddEndpointFilter(async (context, next) =>
            peers.Serves(context.HttpContext) ? await next(context) : Results.NotFound());
}

/// <summary>
/// The routes a peer calls with its suite certificate, on the console's listener for peers (and <c>GET /api/v1/trust/keys</c>, which takes anyone): <c>POST /api/v1/trust/renew</c>,
/// <c>POST /api/v1/trust/policy</c> and, for a host, <c>POST /api/v1/trust/vault</c>, <c>.../vault/audit-settings</c>, <c>POST /api/v1/trust/vault/reconciler</c> and the seal key's <c>POST /api/v1/trust/vault/seal</c>,
/// <c>.../seal/waiting</c>, <c>.../seal/given</c> and <c>.../seal/set-up</c>. The certificate its TLS handshake presented must be one the console issued, not revoked and not ended.
/// Design: docs/suite-trust.md#renewal
/// </summary>
public static class ConsoleSuiteTrustRoutes
{
    private const int MaxBody = 16 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void Map(WebApplication app, ConsolePeersListener peers)
    {
        app.MapPost(TrustPaths.Renew, (HttpContext http, ConsoleSuiteTrust trust) =>
            AnswerAsync(http, call => trust.RenewAsync(http.Connection.ClientCertificate, call.Request, call.Held, call.Proof, http.RequestAborted), "renewal"))
            .AllowAnonymous().OnPeersListener(peers);
        app.MapPost(TrustPaths.Vault, (HttpContext http, ConsoleSuiteTrust trust) =>
            AnswerAsync(http, call => trust.VaultAsync(http.Connection.ClientCertificate, call.Request, call.Held, call.Proof, http.RequestAborted), "request for a vault node's certificate"))
            .AllowAnonymous().OnPeersListener(peers);
        app.MapPost(TrustPaths.Reconciler, (HttpContext http, ConsoleSuiteTrust trust) =>
            AnswerAsync(http, call => trust.ReconcilerAsync(http.Connection.ClientCertificate, call.Request, call.Held, call.Proof, http.RequestAborted), "request for a zone's reconciler's certificate"))
            .AllowAnonymous().OnPeersListener(peers);
        app.MapPost(TrustPaths.VaultAuditSettings, (HttpContext http, ConsoleSuiteTrust trust, ConsoleVaultAudit audit) =>
            AnswerAsync(http, _ => trust.VaultAuditSettingsAsync(http.Connection.ClientCertificate, audit.Read, http.RequestAborted), "request for the audit log's settings"))
            .AllowAnonymous().OnPeersListener(peers);
        app.MapPost(TrustPaths.Seal, (HttpContext http, ConsoleSuiteTrust trust) =>
            AnswerAsync(http, call => trust.SealAsync(http.Connection.ClientCertificate, call.Request, call.Proof, http.RequestAborted), "request for a zone's seal key"))
            .AllowAnonymous().OnPeersListener(peers);
        app.MapPost(TrustPaths.SealWaiting, (HttpContext http, ConsoleSuiteTrust trust) =>
            AnswerAsync(http, call => trust.SealWaitingAsync(http.Connection.ClientCertificate, call.Request, call.Proof, http.RequestAborted), "look for requests for a seal key"))
            .AllowAnonymous().OnPeersListener(peers);
        app.MapPost(TrustPaths.SealGiven, (HttpContext http, ConsoleSuiteTrust trust) =>
            AnswerAsync(http, call => trust.SealGivenAsync(http.Connection.ClientCertificate, call.Request, call.Proof, http.RequestAborted), "answer to a request for a seal key"))
            .AllowAnonymous().OnPeersListener(peers);
        app.MapPost(TrustPaths.SealSetUp, (HttpContext http, ConsoleSuiteTrust trust) =>
            AnswerAsync(http, call => trust.SealSetUpAsync(http.Connection.ClientCertificate, call.Request, call.Proof, http.RequestAborted), "record of a cluster's set-up"))
            .AllowAnonymous().OnPeersListener(peers);
        app.MapPost(TrustPaths.SealState, (HttpContext http, ConsoleSuiteTrust trust) =>
            AnswerAsync(http, call => trust.SealStateAsync(http.Connection.ClientCertificate, call.Request, call.Proof, http.RequestAborted), "question whether a cluster is set up"))
            .AllowAnonymous().OnPeersListener(peers);
        // the key list is public, as the root is: the root's signature proves it, and a peer that holds an older one reads it here before it can take
        // the console's certificate made with the new issuing key
        app.MapGet(TrustPaths.Keys, (ConsoleSuiteTrust trust) => trust.KeyListText is { } keys ? Results.Text(keys, "application/json") : Results.NotFound())
            .AllowAnonymous().OnPeersListener(peers);
        app.MapPost(TrustPaths.Policy, (HttpContext http, ConsoleSuiteTrust trust) =>
            AnswerAsync(http, call => trust.PolicyAsync(http.Connection.ClientCertificate, call.Held, http.RequestAborted), "fetch of the policy"))
            .AllowAnonymous().OnPeersListener(peers);
    }

    private static async Task<IResult> AnswerAsync<T>(HttpContext http, Func<TrustCall, Task<T>> answer, string what)
    {
        if (http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = MaxBody;
        TrustCall? call;
        try { call = await http.Request.ReadFromJsonAsync<TrustCall>(Json, http.RequestAborted); }
        catch (Exception ex) when (ex is JsonException or Microsoft.AspNetCore.Http.BadHttpRequestException or InvalidOperationException) { call = null; }
        if (call is null) return Results.Json(new { error = "the request is not valid JSON" }, Json, statusCode: StatusCodes.Status400BadRequest);
        try { return Results.Json(await answer(call), Json); }
        catch (SuiteTrustRefusedException ex)
        {
            // recovery: a refused peer is answered 403 with the reason
            http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("DbDataKit.Server.Trust").LogWarning(ex, "A peer's {What} was refused: {Reason}", what, ex.Message);
            return Results.Json(new { error = ex.Message }, Json, statusCode: StatusCodes.Status403Forbidden);
        }
    }
}

/// <summary>
/// Keeps the console's side of the suite's trust current while it runs: opens the authority at the start, renews the console's own certificate, and
/// pushes the policy to every server it manages every hour, signed again with a new issue time even when nothing changed, and at once when it changed (a
/// revocation, a new key). Each push is recorded in the console's link health, by server.
/// Design: docs/suite-trust.md#the-policy
/// </summary>
public sealed class ConsoleTrustUpkeep(ConsoleSuiteTrust trust, InstanceRegistry registry, ConsoleRelay relay, LinkBook links, ILogger<ConsoleTrustUpkeep>? log = null,
    TimeProvider? clock = null) : BackgroundService
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim _changed = new(0, 1);

    /// <summary>
    /// Opens the suite's authority before the console's listeners serve, so the first join command or join finds the root; a failure here is logged and
    /// retried by the loop, and the console still starts.
    /// </summary>
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await trust.EnsureAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // retry: the authority is opened again every ten minutes
            log?.LogWarning(ex, "The suite's authority could not be opened at the start; it is tried again every ten minutes: {Message}", ex.Message);
        }
        await base.StartAsync(cancellationToken);
    }

    [DbDataKit.Failures.FailureEdge("each pass of the peers loop")]
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        trust.Changed += Signal;
        try
        {
            var pushed = DateTimeOffset.MinValue;
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await trust.EnsureAsync(stoppingToken);
                    if (_clock.GetUtcNow() - pushed >= PublishedPolicy.UpdateEvery)
                    {
                        await PushAsync(stoppingToken);
                        pushed = _clock.GetUtcNow();
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (log is not null) DbDataKit.Failures.FailureLog.Fail(log, ex, "keeping the suite's trust current", level: Microsoft.Extensions.Logging.LogLevel.Warning);
                }
                // ten minutes, or at once when the policy changed
                if (await _changed.WaitAsync(SuiteTrustKeeper.Interval, stoppingToken)) pushed = DateTimeOffset.MinValue;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            trust.Changed -= Signal;
        }
    }

    private void Signal()
    {
        try { _changed.Release(); }
        catch (SemaphoreFullException) { /* a push is already waiting */ }
    }

    /// <summary>Signs the policy now and sends it to every server the console manages; each server's answer goes into the link health.</summary>
    public async Task PushAsync(CancellationToken ct)
    {
        await trust.PublishAsync(null, ct);
        await Task.WhenAll(registry.All().Select(async instance =>
        {
            var peer = ConsoleSuiteTrust.PolicyPeer(instance);
            // each server is sent its own part of the policy: no rule, certificate or secret name of a zone it is not in
            if (!SuiteKinds.All.Contains(instance.Kind) || trust.PartFor(new SuiteName(instance.Kind, instance.Group, instance.InstanceId)) is not { } policy) return;
            try
            {
                var (status, body) = await relay.CallAsConsoleAsync(instance, ServerRole.Admin, HttpMethod.Post, TrustPaths.Push, new { policy }, ct);
                if (status is >= 200 and < 300) trust.Delivered(instance);
                else
                    links.Failed(LinkNames.Policy, peer, status switch { 502 or 504 => LinkFailure.Network, 401 or 403 => LinkFailure.Refused, _ => LinkFailure.Answer },
                        $"the server answered {status}" + (body?["error"]?.GetValue<string>() is { } error ? ": " + error : ""));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or IOException)
            {
                links.Failed(LinkNames.Policy, peer, LinkBook.Classify(ex), ex.Message);
            }
        }));
    }
}
