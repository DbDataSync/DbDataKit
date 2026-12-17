using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Recovery;

/// <summary>
/// <c>GET /api/v1/recovery</c> of a server the console manages (the Gateway, the Runner, the Workspace): its <see cref="RecoveryReport"/>, which the
/// console's restore screens read through the relay. It names files, folders, secrets and dates, never a value or a key, and needs a paired console's
/// administrator, as the screens that show it do.
/// Design: docs/configuration.md#the-consoles-restore-screens
/// </summary>
public static class RecoveryEndpoint
{
    public const string Path = "/api/v1/recovery";

    /// <summary>Maps the call; <paramref name="sources"/> is asked on every call, so the report is of the server as it is then.</summary>
    public static IEndpointRouteBuilder MapRecoveryReport(this IEndpointRouteBuilder endpoints, Func<RecoverySources> sources, TimeProvider? clock = null)
    {
        endpoints.MapGet(Path, async (HttpContext context) =>
        {
            var token = context.ManagementTokenOrNull();
            if (token is null) return Results.Json(new { error = "A paired console's token is needed." }, statusCode: StatusCodes.Status401Unauthorized);
            if (!ManagementAuthorization.Authorize(token, ServerRole.Admin).Allowed) return Results.Json(new { error = "This needs the admin role." }, statusCode: StatusCodes.Status403Forbidden);
            var given = sources();
            var report = await RecoveryReports.BuildAsync(given.Log is null ? given with { Log = context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger(typeof(RecoveryEndpoint)) } : given, clock, context.RequestAborted);
            return Results.Text(report.ToJson().ToJsonString(), "application/json");
        });
        return endpoints;
    }
}
