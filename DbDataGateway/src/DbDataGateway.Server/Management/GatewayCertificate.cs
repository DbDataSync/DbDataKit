using System.Text.Json.Nodes;
using DbDataKit.Web.Trust;
using DbDataKit.Trust;
using DbDataGateway.Server.Data;
using DbDataGateway.Server.Tls;

namespace DbDataGateway.Server.Management;

/// <summary>
/// The management listener's certificate and the recent failures (the newest details the Gateway kept, in the words its clients were told, with their ids; <c>failure show</c> reads one whole) through the management API. The certificate is described, never its key: the
/// Gateway's suite certificate once it joined (it renews it itself), the self-signed one it serves before that.
/// Design: docs/suite-trust.md#renewal
/// </summary>
public sealed class GatewayCertificate(GatewayOwnCertificate holder, SuiteTrustFolder trust, DbDataKit.Failures.IFailureDetails failures, TimeProvider? clock = null)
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

    private JsonObject Describe() => CertificateDescription.DescribeServed(trust, holder.Management?.Current, _clock.GetUtcNow());

    private JsonObject Failures() => new()
    {
        ["failures"] = new JsonArray([.. failures.Recent(50).Select(f => (JsonNode)new JsonObject
        {
            ["id"] = f.Id, ["at"] = f.At, ["where"] = f.Where, ["kind"] = f.Kind, ["code"] = f.Code, ["message"] = f.Words,
        })]),
    };
}
