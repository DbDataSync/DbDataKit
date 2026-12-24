using System.Text.Json.Nodes;
using DbDataKit.Operations;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

public sealed record SecretBody(string Value);

/// <summary>A pasted webhook address, with (for a service the editor does not know) the path segments (from 0) and query keys that are secret.</summary>
public sealed record WebhookBody(string Url, int[]? PathSegments = null, string[]? QueryKeys = null);

/// <summary>
/// The Connections screen's calls. Each runs one of <see cref="ConnectionOperations"/> as the signed-in person, which decides who may and records the call:
/// listing never holds a secret, and a typed secret is in no answer, no audit entry and no file. Starting and finishing a provider's consent page are the
/// browser's steps, so they stay routes for an administrator, recorded in the agents' audit.
/// </summary>
[ApiController]
[Authorize(Policy = Policies.Viewer)]
[Route("api/outside-connections")]
public sealed class OutsideConnectionsController(ConsoleConnections connections, ConsoleAgents agents, ConnectionOperations operations, OperationPipeline pipeline, CurrentUser currentUser) : ControllerBase
{
    private string PersonId => User.FindFirst(ConsoleHost.Auth.UserIdClaim)?.Value ?? User.Identity?.Name ?? "unknown";

    private void Audit(string action, string name, string detail) => agents.Store.RecordAudit(null, null, action, PersonId, "console", "1", "console", name, null, detail);

    /// <summary>The step as the agents' record of connections has it (what was done to which connection, never a secret), then the answer.</summary>
    private OkObjectResult Recorded(string action, string name, string detail, object? value)
    {
        Audit(action, name, detail);
        return Ok(value);
    }

    private async Task<IActionResult> RunAsync(Operation operation, JsonObject input, Func<object?, IActionResult> answer, CancellationToken cancellation)
    {
        var result = await OperationActions.RunAsync(pipeline, operation, currentUser, input, cancellation);
        return result.Error is { } error ? OperationActions.Refused(error) : answer(result.Value);
    }

    [HttpGet]
    public Task<IActionResult> List(CancellationToken ct) => RunAsync(operations.List, OperationActions.Input(), Ok, ct);

    [HttpGet("template")]
    public Task<IActionResult> Template([FromQuery] string kind, [FromQuery] string name, [FromQuery] string? flavor, CancellationToken ct) =>
        RunAsync(operations.Template, OperationActions.Input(("kind", kind), ("name", name), ("flavor", flavor)), Ok, ct);

    [HttpPost("{name}/check")]
    public Task<IActionResult> Check(string name, [FromBody] YamlBody body, CancellationToken ct) =>
        RunAsync(operations.Check, OperationActions.Input(("name", name), ("yaml", body.Yaml)), Ok, ct);

    [HttpPut("{name}")]
    public Task<IActionResult> Save(string name, [FromBody] YamlBody body, CancellationToken ct) =>
        RunAsync(operations.Write, OperationActions.Input(("name", name), ("yaml", body.Yaml)), v => Recorded("connection-saved", name, "the connection's file was saved", v), ct);

    [HttpDelete("{name}")]
    public Task<IActionResult> Delete(string name, CancellationToken ct) => RunAsync(operations.Remove, OperationActions.Input(("name", name)), _ => { Audit("connection-removed", name, "the connection's file was removed"); return NoContent(); }, ct);

    /// <summary>Signs in as the file says and calls the system once; says in words whether it was reached and whether it accepted the sign-in. The answer holds no secret.</summary>
    [HttpPost("{name}/test")]
    public Task<IActionResult> Test(string name, [FromQuery] string? server, CancellationToken ct) => RunAsync(operations.Test, server is null ? OperationActions.Input(("name", name)) : OperationActions.Input(("name", name), ("server", server)), v => Recorded("connection-tested", name, v is ConnectionTested { Ok: false } t ? t.Message : "the test passed", v), ct);

    /// <summary>
    /// Paste a webhook address: it is split into the visible template and the secret parts, each part is kept in the secret store, and only the template and the references come back.
    /// 422 when nothing is recognised and nothing is chosen (the answer says how many path segments there are and names the query keys, so the person can choose).
    /// </summary>
    [HttpPost("{name}/webhook")]
    public Task<IActionResult> Webhook(string name, [FromBody] WebhookBody body, CancellationToken ct) =>
        RunAsync(operations.Webhook, OperationActions.Input(("name", name), ("url", body.Url),
                ("path_segments", body.PathSegments is null ? null : new JsonArray([.. body.PathSegments.Select(i => (JsonNode?)i)])),
                ("query_keys", body.QueryKeys is null ? null : new JsonArray([.. body.QueryKeys.Select(k => (JsonNode?)k)]))),
            v => v is ConnectionWebhookSplit { Detected: false } w ? UnprocessableEntity(new { detected = false, error = w.Error, pathSegments = w.PathSegments, queryKeys = w.QueryKeys }) : Recorded("connection-webhook-split", name, v is ConnectionWebhookSplit w2 ? $"a {w2.Service} address was split: template {w2.Template}, secret parts {string.Join(", ", w2.Secrets?.Keys ?? [])}" : "", v), ct);

    /// <summary>Authorize (plan 27a IX03): the address of the provider's consent page for an authorization-code connection; the person is sent there and the provider returns them to <see cref="OAuthCallback"/>.</summary>
    [HttpPost("{name}/authorize")]
    [Authorize(Policies.Admin)]
    public IActionResult Authorize(string name)
    {
        if (!ConsoleConnections.IsName(name)) return BadRequest(new { error = "That is not a connection's name." });
        var redirect = $"{Request.Scheme}://{Request.Host}/api/outside-connections/oauth/callback";
        if (connections.BeginConsent(name, redirect) is not { } url) return BadRequest(new { error = $"`{name}` is not a saved connection with `sign_in.method: oauth2_authorization_code`." });
        Audit("connection-consent-started", name, "a person was sent to the provider to give consent");
        return Ok(new { url, redirectUri = redirect });
    }

    /// <summary>Where the provider returns the person after consent (the redirect address to register with the provider). It keeps the refresh token as a secret and sends the person back to the Connections screen with the outcome in words.</summary>
    [HttpGet("oauth/callback")]
    [Authorize(Policies.Admin)]
    public async Task<IActionResult> OAuthCallback([FromQuery] string? code, [FromQuery] string? state, [FromQuery] string? error, CancellationToken cancellation)
    {
        var outcome = await connections.CompleteConsentAsync(state, code, error, cancellation);
        Audit(outcome.Ok ? "connection-consent-given" : "connection-consent-failed", outcome.Connection ?? "-", outcome.Ok ? "the refresh token was stored" : outcome.Message);
        return Redirect($"/connections?consent={(outcome.Ok ? "ok" : "failed")}&connection={Uri.EscapeDataString(outcome.Connection ?? "")}&message={Uri.EscapeDataString(outcome.Message)}");
    }

    /// <summary>The provider is asked to revoke the refresh token (when the connection names a revoke address) and the token is forgotten here.</summary>
    [HttpPost("{name}/revoke")]
    public Task<IActionResult> Revoke(string name, CancellationToken ct) => RunAsync(operations.Revoke, OperationActions.Input(("name", name)), v => Recorded("connection-consent-revoked", name, ((ConnectionRevoked)v!).Message, v), ct);

    /// <summary>Keeps a typed secret (a key, a password, a client secret, a certificate) in the console's secret store under the connection's name and gives the reference to write in the file.</summary>
    [HttpPut("{name}/secrets/{field}")]
    public Task<IActionResult> SetSecret(string name, string field, [FromBody] SecretBody body, CancellationToken ct) =>
        RunAsync(operations.SecretSet, OperationActions.Input(("name", name), ("field", field), ("value", body.Value)), v => Recorded("connection-secret-set", name, $"a {field} was stored for the connection, as {((ConnectionSecretStored)v!).Reference}", v), ct);
}
