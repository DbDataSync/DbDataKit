using System.Text.Json.Nodes;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Data;
using DbDataGateway.Server.Tls;

namespace DbDataGateway.Server.Management;

/// <summary>
/// The server certificate and the recent failures through the management API. The certificate is described (never its key), with what the console's
/// renewal reads: its fingerprint, whether its names still cover the machine's, whether the Gateway makes it itself and the next certificate staged, if
/// any. The console renews it with the shared calls (<see cref="ManagementCertificateEndpoints"/>); a gateway that joined no console renews it itself.
/// Design: docs/install.md#renewing-the-management-certificates
/// </summary>
public sealed class GatewayCertificate(GatewayOwnCertificate holder, Func<GatewayOptions> options, RecentFailures failures, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public ManagementResult Handle(string method, string[] rest, string? body, ManagementCaller caller)
    {
        switch (rest)
        {
            case ["certificate"] when method == "GET": return ManagementResult.Ok(Describe());
            case ["failures"] when method == "GET": return ManagementResult.Ok(Failures());
            default: return ManagementResult.Problem(404, "There is no such call.");
        }
    }

    private JsonObject Describe()
    {
        var mode = options().Tls.Mode.ToString().ToLowerInvariant();
        var now = _clock.GetUtcNow();
        if (holder.Management is not { } management) return CertificateStatusEndpoint.Describe(null, mode, now, GatewayTls.RenewBeforeDays);
        var result = ManagementCertificateEndpoints.Describe(management, mode, now);
        if (management.Current is { } certificate) result["needs_renewal"] = management.Due(certificate);
        return result;
    }

    private JsonObject Failures() => new()
    {
        ["failures"] = new JsonArray([.. failures.Newest().Select(f => (JsonNode)new JsonObject
        {
            ["at"] = f.At, ["data_source"] = f.DataSource, ["kind"] = f.Kind, ["code"] = f.Code, ["engine"] = f.Engine, ["message"] = f.Message,
        })]),
    };
}
