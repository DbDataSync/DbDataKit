using System.Text.Json.Nodes;
using DbDataKit.Operations;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

/// <summary>
/// The Vault audit log screen: <c>GET</c> and <c>PUT api/vault-audit</c> for the settings and <c>POST api/vault-audit/search</c>, each running one of
/// <see cref="ConsoleVaultAuditOperations"/> as the signed-in person, which decides who may and records the call.
/// Design: docs/vaults.md#the-audit-log
/// </summary>
[ApiController]
[Route("api/vault-audit")]
[Authorize(Policies.Viewer)]
public sealed class VaultAuditController(ConsoleVaultAuditOperations operations, OperationPipeline pipeline, CurrentUser currentUser) : ControllerBase
{
    private async Task<IActionResult> RunAsync(Operation operation, JsonObject input, CancellationToken cancellation)
    {
        var result = await OperationActions.RunAsync(pipeline, operation, currentUser, input, cancellation);
        return result.Error is { } error ? OperationActions.Refused(error) : Ok(result.Value);
    }

    [HttpGet]
    public Task<IActionResult> Show(CancellationToken ct) => RunAsync(operations.Show, OperationActions.Input(), ct);

    [HttpPut]
    [Authorize(Policies.Admin)]
    public Task<IActionResult> Set([FromBody] VaultAuditSetInput body, CancellationToken ct) =>
        RunAsync(operations.Set, new JsonObject { ["days"] = body.Days, ["syslog"] = body.Syslog, ["syslog_ca"] = body.SyslogCa }, ct);

    [HttpPost("search")]
    [Authorize(Policies.Admin)]
    public Task<IActionResult> Search([FromBody] VaultAuditSearchInput body, CancellationToken ct) =>
        RunAsync(operations.Search, new JsonObject { ["certificate"] = body.Certificate, ["from"] = body.From, ["to"] = body.To, ["limit"] = body.Limit }, ct);
}
