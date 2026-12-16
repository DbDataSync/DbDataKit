using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Hosting.Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Hosting;

namespace DbDataKit.Web.Trust;

/// <summary>
/// The calls a console renews a server's management certificate with, the same on every server (the Runner, the Workspace, the Gateway, the ODBC proxy):
/// <list type="bullet">
/// <item><c>GET /api/v1/certificate</c> (viewer): the certificate served (<see cref="CertificateStatusEndpoint.Describe"/>) with its <c>fingerprint</c>,
/// whether its names still cover the machine's, whether the server makes it itself (<c>renewable</c>) and the <c>staged</c> one waiting, if any.</item>
/// <item><c>POST /api/v1/certificate/next</c> (administrator): makes the next certificate and keeps it without serving it; the same one again until it is switched to.</item>
/// <item><c>POST /api/v1/certificate/switch</c> (administrator) with <c>{"fingerprint": ...}</c>: serves the staged certificate from the next connection on; a
/// refusal (409) leaves the current one served.</item>
/// <item><c>PUT /api/v1/certificate/console</c> (administrator, a console's own token) with <c>{"fingerprint": ..., "not_after": ...}</c>: adds the calling
/// console's next certificate to this server's trust list of that console, before the console switches to it.</item>
/// </list>
/// The console makes these calls over the link the old certificate authenticates, so a renewal needs nothing a person holds.
/// Design: docs/install.md#renewing-the-management-certificates
/// </summary>
public static class ManagementCertificateEndpoints
{
    public const string NextPath = CertificateStatusEndpoint.Path + "/next";
    public const string SwitchPath = CertificateStatusEndpoint.Path + "/switch";
    public const string ConsolePath = CertificateStatusEndpoint.Path + "/console";

    /// <summary>The audit verbs of the three calls; the outcome is <see cref="DbDataKit.State.AuditEvent.Ok"/> or <see cref="DbDataKit.State.AuditEvent.Refused"/>.</summary>
    public const string StageVerb = "certificate.stage", SwitchVerb = "certificate.switch", TrustConsoleVerb = "certificate.trust_console";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record SwitchBody(string? Fingerprint);

    private sealed record ConsoleBody(string? Fingerprint, DateTimeOffset? NotAfter);

    /// <summary>The certificate served, described with what a renewal needs to know.</summary>
    public static JsonObject Describe(ManagementCertificate certificate, string mode, DateTimeOffset now)
    {
        var current = certificate.Current;
        var result = CertificateStatusEndpoint.Describe(current, mode, now, certificate.Options.RenewBeforeDays);
        result["renewable"] = certificate.Renewable;
        if (current is null) return result;
        result["fingerprint"] = CertificateFingerprint.Of(current);
        result["names_covered"] = certificate.CoversNames(current);
        result["staged"] = certificate.Staged is { } staged && staged.Thumbprint != current.Thumbprint
            ? new JsonObject { ["fingerprint"] = CertificateFingerprint.Of(staged), ["not_after"] = new DateTimeOffset(staged.NotAfter.ToUniversalTime(), TimeSpan.Zero) }
            : null;
        return result;
    }

    /// <param name="endpoints">The server's routes.</param>
    /// <param name="certificate">The server's management certificate.</param>
    /// <param name="consoles">The consoles this server joined, whose trust lists a console's next certificate is added to; null on a server that keeps none.</param>
    /// <param name="mode">How the certificate is made, as the server says it.</param>
    /// <param name="clock">The time days left are counted from.</param>
    /// <param name="audit">Told of each change and refusal: the verb (<see cref="StageVerb"/>, <see cref="SwitchVerb"/>, <see cref="TrustConsoleVerb"/>), the outcome (<c>ok</c> or <c>refused</c>) and a detail as a JSON object without any key.</param>
    public static IEndpointRouteBuilder MapManagementCertificate(this IEndpointRouteBuilder endpoints, ManagementCertificate certificate, JoinedConsoles? consoles = null,
        string mode = "self-signed", TimeProvider? clock = null, Action<HttpContext, string, string, string>? audit = null)
    {
        var time = clock ?? TimeProvider.System;
        endpoints.MapGet(CertificateStatusEndpoint.Path, (HttpContext context) =>
            Refusal(context, ServerRole.Viewer) ?? Results.Json(Describe(certificate, mode, time.GetUtcNow())));
        return endpoints.MapCertificateRenewal(certificate, consoles, audit);
    }

    /// <summary>
    /// Maps the three calls of the renewal (<c>next</c>, <c>switch</c>, <c>console</c>) without the status route, for a server that describes its
    /// certificate on a route of its own and adds <see cref="Describe"/>'s fields to it (the Gateway).
    /// </summary>
    /// <param name="endpoints">The server's routes.</param>
    /// <param name="certificate">The server's management certificate.</param>
    /// <param name="consoles">The consoles this server joined; null on a server that keeps none.</param>
    /// <param name="audit">Told of each change and refusal, as for <see cref="MapManagementCertificate"/>.</param>
    public static IEndpointRouteBuilder MapCertificateRenewal(this IEndpointRouteBuilder endpoints, ManagementCertificate certificate, JoinedConsoles? consoles = null,
        Action<HttpContext, string, string, string>? audit = null)
    {
        endpoints.MapPost(NextPath, (HttpContext context) =>
        {
            if (Refusal(context, ServerRole.Admin) is { } refused) return refused;
            try
            {
                var staged = certificate.Stage();
                audit?.Invoke(context, StageVerb, Ok, Detail("fingerprint", CertificateFingerprint.Of(staged)));
                return Results.Json(new { fingerprint = CertificateFingerprint.Of(staged), not_after = new DateTimeOffset(staged.NotAfter.ToUniversalTime(), TimeSpan.Zero) });
            }
            catch (NotSupportedException ex)
            {
                audit?.Invoke(context, StageVerb, Refused, Detail("reason", ex.Message));
                return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status409Conflict);
            }
        });

        endpoints.MapPost(SwitchPath, async (HttpContext context) =>
        {
            if (Refusal(context, ServerRole.Admin) is { } refused) return refused;
            var body = await ReadAsync<SwitchBody>(context);
            if (body?.Fingerprint is not { Length: > 0 } fingerprint) return Results.Json(new { error = "Name the fingerprint of the staged certificate." }, statusCode: StatusCodes.Status400BadRequest);
            try
            {
                var served = certificate.Switch(fingerprint);
                audit?.Invoke(context, SwitchVerb, Ok, Detail("fingerprint", fingerprint));
                return Results.Json(new { fingerprint = CertificateFingerprint.Of(served), not_after = new DateTimeOffset(served.NotAfter.ToUniversalTime(), TimeSpan.Zero) });
            }
            catch (CertificateSwitchException ex)
            {
                audit?.Invoke(context, SwitchVerb, Refused, Detail("reason", ex.Message));
                return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status409Conflict);
            }
        });

        endpoints.MapPut(ConsolePath, async (HttpContext context) =>
        {
            if (Refusal(context, ServerRole.Admin) is { } refused) return refused;
            var token = context.ManagementToken();
            if (!token.IsConsole) return Results.Json(new { error = "Only a console adds its own certificate." }, statusCode: StatusCodes.Status403Forbidden);
            var body = await ReadAsync<ConsoleBody>(context);
            if (body?.Fingerprint is not { Length: > 0 } fingerprint || ParseFingerprint(fingerprint) is not { } parsed)
                return Results.Json(new { error = "Name the fingerprint of the console's next certificate." }, statusCode: StatusCodes.Status400BadRequest);
            var listed = consoles?.Trust(token.Client.Id, parsed, body.NotAfter) == true;
            audit?.Invoke(context, TrustConsoleVerb, listed ? Ok : Refused, listed ? Detail("fingerprint", parsed) : Detail("reason", "this server did not join that console"));
            return Results.Json(new { listed });
        });
        return endpoints;
    }

    private const string Ok = DbDataKit.State.AuditEvent.Ok, Refused = DbDataKit.State.AuditEvent.Refused;

    private static string Detail(string name, string value) => new JsonObject { [name] = value }.ToJsonString();

    /// <summary>64 hex digits, bare or as the join command writes them (<c>sha256:</c> first); null when it is neither.</summary>
    private static string? ParseFingerprint(string text) =>
        Thumbprints.Parse(text) ?? (text.Trim() is { Length: 64 } hex && hex.All(Uri.IsHexDigit) ? hex.ToLowerInvariant() : null);

    private static IResult? Refusal(HttpContext context, ServerRole needed)
    {
        var token = context.ManagementTokenOrNull();
        if (token is null) return Results.Json(new { error = "A paired console's token is needed." }, statusCode: StatusCodes.Status401Unauthorized);
        return ManagementAuthorization.Authorize(token, needed).Allowed ? null
            : Results.Json(new { error = $"This needs the {string.Join('+', ServerRoles.Names(needed))} role." }, statusCode: StatusCodes.Status403Forbidden);
    }

    private static async Task<T?> ReadAsync<T>(HttpContext context) where T : class
    {
        try { return await context.Request.ReadFromJsonAsync<T>(Json, context.RequestAborted); }
        catch (Exception ex) when (ex is JsonException or Microsoft.AspNetCore.Http.BadHttpRequestException or InvalidOperationException) { return null; }
    }

    /// <summary>A listener that presents what <paramref name="served"/> holds at each handshake, so a switched certificate is served without a restart.</summary>
    public static ListenOptions UseHttps(this ListenOptions listen, ServedCertificate served) =>
        listen.UseHttps(https => https.ServerCertificateSelector = (_, _) => served.Current);
}

/// <summary>
/// Runs <see cref="ManagementCertificate.Upkeep"/> at the start and then every <see cref="Interval"/>: a server that joined no console (<c>renewItself</c>)
/// renews its own certificate when it is due, and every server takes its group's certificate and a replaced file or store certificate. A failure is logged and
/// the certificate served stays.
/// </summary>
public sealed class ManagementCertificateUpkeep(ManagementCertificate certificate, Func<bool> renewItself, ILogger log, TimeProvider? clock = null) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock ?? TimeProvider.System);
        try
        {
            do Check();
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    /// <summary>One check; true when the served certificate changed.</summary>
    public bool Check()
    {
        try { return certificate.Upkeep(renewItself()); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.LogError(ex, "The certificate could not be checked or renewed; the one served stays in use.");
            return false;
        }
    }
}
