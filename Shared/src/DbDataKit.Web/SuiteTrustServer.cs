using System.Text.Json;
using DbDataKit.Monitoring;
using DbDataKit.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Web.Trust;

/// <summary>
/// A server's half of the suite's trust while it runs: the keeper that renews its certificate and fetches the policy from the console it joined
/// (at the start and every <see cref="SuiteTrustKeeper.Interval"/>), and the peer's link health, which the keeper and the server's other links record.
/// Design: docs/suite-trust.md#on-each-trusted-suite-peer
/// </summary>
/// <param name="folder">The server's trust folder.</param>
/// <param name="links">The server's link health.</param>
/// <param name="log">Where a failed pass is logged.</param>
/// <param name="clock">The clock.</param>
public sealed class SuiteTrustService(SuiteTrustFolder folder, LinkBook links, ILogger? log = null, TimeProvider? clock = null) : BackgroundService
{
    /// <summary>The server's trust folder.</summary>
    public SuiteTrustFolder Folder => folder;

    /// <summary>The server's link health.</summary>
    public LinkBook Links => links;

    /// <summary>The client of the server's calls to other peers, which presents its suite certificate.</summary>
    public SuiteClient Client { get; } = new(folder);

    /// <summary>The keeper the service runs.</summary>
    public SuiteTrustKeeper Keeper { get; } = new(folder, folder.Console, null, clock, links, imported: ImportedOnMachine());

    // the part of the policy imported on the machine, which a service under a host asks its host for; none for a service no host started
    private static Func<string, CancellationToken, Task<string?>>? ImportedOnMachine() =>
        Environment.GetEnvironmentVariable(DbDataKit.Secrets.Store.HostApiProtocol.VariableName) is { Length: > 0 } endpoint
            ? (part, ct) => Task.Run(() => DbDataKit.Secrets.Store.HostApiProtocol.GetPolicy(endpoint, part, TimeSpan.FromSeconds(10)), ct)
            : null;

    [DbDataKit.Failures.FailureEdge("each pass of the trust follower")]
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Keeper.RunOnceAsync(stoppingToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // the link health holds the failure; the next pass tries again
                if (log is not null) DbDataKit.Failures.FailureLog.Fail(log, ex, "keeping the suite's trust current", level: Microsoft.Extensions.Logging.LogLevel.Warning);
            }
            try { await Task.Delay(SuiteTrustKeeper.Interval, clock ?? TimeProvider.System, stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }
}

/// <summary>How a server registers its half of the suite's trust.</summary>
public static class SuiteTrustServices
{
    /// <summary>
    /// Registers the server's link health, kept in <c>trust/links.json</c>, and its <see cref="SuiteTrustService"/> (as a hosted service), with its
    /// trust folder in <c>trust/</c> of <paramref name="volume"/> and the key of its certificate in <paramref name="secrets"/>.
    /// </summary>
    public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddSuiteTrust(this Microsoft.Extensions.DependencyInjection.IServiceCollection services, string volume,
        Func<DbDataKit.Secrets.Store.EncryptedFileSecretStore> secrets) => services.AddSuiteTrust(Folder(volume, secrets));

    /// <summary>The trust folder of a server: <c>trust/</c> of <paramref name="volume"/>, with the key of its certificate in <paramref name="secrets"/>, opened when it is first needed.</summary>
    public static SuiteTrustFolder Folder(string volume, Func<DbDataKit.Secrets.Store.EncryptedFileSecretStore> secrets)
    {
        var store = new Lazy<DbDataKit.Secrets.Store.EncryptedFileSecretStore>(secrets);
        return new SuiteTrustFolder(SuiteTrustFolder.In(volume), new LazySuiteKeys(() => new SecretStoreSuiteKeys(store.Value, store.Value)));
    }

    /// <summary>As the other overload, with the server's trust folder already made (<see cref="Folder"/>), so the server's listeners and clients use the same one.</summary>
    public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddSuiteTrust(this Microsoft.Extensions.DependencyInjection.IServiceCollection services, SuiteTrustFolder folder)
    {
        // kept beside the trust it records, so a restart loses no record of when a link last worked
        services.AddSingleton(sp => new LinkBook(Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetService<TimeProvider>(sp),
            Path.Combine(folder.Folder, LinkBook.FileName)));
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, sp =>
        {
            return new SuiteTrustService(folder, Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<LinkBook>(sp),
                Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetService<ILoggerFactory>(sp)?.CreateLogger("DbDataKit.Trust"));
        });
        Microsoft.Extensions.DependencyInjection.ServiceCollectionHostedServiceExtensions.AddHostedService(services,
            sp => Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<SuiteTrustService>(sp));
        return services;
    }
}

/// <summary>
/// The routes every server maps for the suite's trust: the push of the published policy by the console (<c>{"policy": ...}</c>, with the console's token; a
/// peer keeps only a policy its root's policy key signed with a number not lower than its own), <c>GET /api/v1/links</c>, the peer's link health for the console's
/// Monitoring, and, for a server that has no route of its own for it, <c>GET /api/v1/certificate</c>: the certificate it serves (its suite certificate once it
/// joined, the self-signed one before), described for Monitoring, never its key.
/// Design: docs/suite-trust.md#on-each-trusted-suite-peer
/// </summary>
public static class SuiteTrustEndpoints
{
    /// <summary>The route of a peer's link health.</summary>
    public const string LinksPath = "/api/v1/links";

    /// <summary>The route that describes the certificate a server serves.</summary>
    public const string CertificatePath = "/api/v1/certificate";

    private const int MaxPolicy = 4 * 1024 * 1024;

    /// <summary>The body of a push: the signed policy as the console publishes it.</summary>
    public sealed record PolicyPush(string? Policy);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Maps the push of the policy and the link health of <paramref name="service"/>; with <paramref name="before"/> (the certificate the server serves until it
    /// holds its suite certificate), also the description of the certificate it serves.
    /// </summary>
    public static IEndpointRouteBuilder MapSuiteTrust(this IEndpointRouteBuilder endpoints, SuiteTrustService service, TimeProvider? clock = null, Func<System.Security.Cryptography.X509Certificates.X509Certificate2?>? before = null)
    {
        if (before is not null)
            endpoints.MapGet(CertificatePath, (HttpContext context) =>
            {
                var token = context.ManagementTokenOrNull();
                if (token is null) return Results.Json(new { error = "The console's token is needed." }, statusCode: StatusCodes.Status401Unauthorized);
                if (!ManagementAuthorization.Authorize(token, ServerRole.Viewer).Allowed) return Results.Json(new { error = "This needs the viewer role." }, statusCode: StatusCodes.Status403Forbidden);
                return Results.Json(CertificateDescription.DescribeServed(service.Folder, before(), (clock ?? TimeProvider.System).GetUtcNow()));
            });
        // the suite's root, to anyone: a person's command line takes it when its fingerprint is the one the person was given
        endpoints.MapGet(SuiteRootPin.RootPath, () => service.Folder.Root() is { } root ? Results.Text(root.ExportCertificatePem(), "application/x-pem-file") : Results.NotFound());
        endpoints.MapPost(TrustPaths.Push, async (HttpContext context) =>
        {
            // the console's token was checked by the management authentication; what is kept is decided by the policy key's signature and its number
            if (context.ManagementTokenOrNull() is null) return Results.Json(new { error = "The console's token is needed." }, statusCode: StatusCodes.Status401Unauthorized);
            if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = MaxPolicy;
            PolicyPush? push;
            try { push = await context.Request.ReadFromJsonAsync<PolicyPush>(Json, context.RequestAborted).ConfigureAwait(false); }
            catch (Exception ex) when (ex is JsonException or BadHttpRequestException or InvalidOperationException) { push = null; }
            if (push?.Policy is not { Length: > 0 } text) return Results.Json(new { error = "The body is {\"policy\": <the signed policy>}." }, Json, statusCode: StatusCodes.Status400BadRequest);
            try
            {
                var kept = service.Keeper.KeepPushed(text, null);
                return Results.Json(new { sequence = kept.Sequence }, Json);
            }
            catch (PublishedPolicyException ex) { return Results.Json(new { error = ex.Message }, Json, statusCode: StatusCodes.Status400BadRequest); }
        });
        endpoints.MapGet(LinksPath, (HttpContext context) =>
        {
            var token = context.ManagementTokenOrNull();
            if (token is null) return Results.Json(new { error = "The console's token is needed." }, statusCode: StatusCodes.Status401Unauthorized);
            if (!ManagementAuthorization.Authorize(token, ServerRole.Viewer).Allowed) return Results.Json(new { error = "This needs the viewer role." }, statusCode: StatusCodes.Status403Forbidden);
            return Results.Json(Describe(service.Links, (clock ?? TimeProvider.System).GetUtcNow(), ManagementAuthorization.Authorize(token, ServerRole.Admin).Allowed), Json);
        });
        return endpoints;
    }

    /// <summary>
    /// The links of <paramref name="links"/> as the route answers them, each with what Monitoring says of it at <paramref name="now"/>. A failure's own
    /// text (an address, a certificate's subject, a peer's answer) is given to an administrator only (<paramref name="withMessages"/>); the viewer
    /// role sees its reason class.
    /// </summary>
    public static object Describe(LinkBook links, DateTimeOffset now, bool withMessages) => new
    {
        links = links.All().Select(all =>
        {
            var l = withMessages ? all : all with { Message = null };
            var finding = l.Evaluate(now);
            return new
            {
            link = l.Link,
            peer = l.Peer,
            last_success = l.LastSuccess,
            last_failure = l.LastFailure,
            failing_since = l.FailingSince,
            reason = l.Reason?.ToString().ToLowerInvariant(),
            message = l.Message,
            deadline = l.Deadline,
            at_deadline = l.AtDeadline,
            severity = finding?.Severity.ToString().ToLowerInvariant(),
            finding = finding?.Message,
            };
        }),
    };
}
