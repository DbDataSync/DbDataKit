using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Outbound;
using DbDataKit.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DbDataKit.Web.Trust;

/// <summary>
/// The outbound list of a server on its management API, for its settings screen:
/// <list type="bullet">
/// <item><c>GET {prefix}/outbound</c> (viewer): <c>{"file", "restricted", "entries", "additions"}</c>. <c>entries</c> is the <c>outbound:</c> setting as written, null when the file has no line (every destination);
/// <c>additions</c> are the destinations the server added itself (<c>{"reason", "destination"}</c>: the console it joined, its telemetry endpoint).</item>
/// <item><c>PUT {prefix}/outbound</c> (administrator), body <c>{"entries": [...]}</c>, or <c>{"entries": null}</c> to remove the line: the entries are checked, written into the settings file and used from then
/// on, with no restart. 400 names the entry that is not valid, and nothing is written.</item>
/// </list>
/// Each change and each refusal is told to <c>audit</c> with the outcome and the number of entries.
/// </summary>
public static class OutboundApi
{
    private const int MaxBody = 64 * 1024;

    /// <summary>What the API tells the host's audit: the outcome (<c>ok</c>, <c>refused</c>, <c>failed</c>) and the words.</summary>
    public delegate void Audit(HttpContext context, string outcome, object detail);

    /// <summary>The verb a change of the list is audited as.</summary>
    public const string SetVerb = "outbound.set";

    /// <param name="app">The server's endpoints.</param>
    /// <param name="prefix">The management API's prefix (<c>/api/v1</c>).</param>
    /// <param name="gate">The server's outbound gate.</param>
    /// <param name="settingsFile">The settings file that holds the <c>outbound:</c> setting (<c>server.yaml</c>).</param>
    /// <param name="allowed">Whether the caller holds the role (<see cref="ServerRole.Viewer"/> to read, <see cref="ServerRole.Admin"/> to change).</param>
    /// <param name="audit">Where each change and refusal is recorded.</param>
    public static void Map(IEndpointRouteBuilder app, string prefix, OutboundGate gate, string settingsFile, Func<HttpContext, ServerRole, bool> allowed, Audit audit)
    {
        var path = $"{prefix.TrimEnd('/')}/outbound";
        var gateLock = new Lock();

        app.MapGet(path, (HttpContext context) =>
            allowed(context, ServerRole.Viewer) ? Results.Json(Describe(gate, settingsFile)) : Error(403, "This needs the viewer role."));

        app.MapPut(path, async (HttpContext context) =>
        {
            if (!allowed(context, ServerRole.Admin))
            {
                audit(context, AuditEvent.Refused, new { status = 403, reason = "the role is not enough" });
                return Error(403, "This needs the admin role.");
            }

            List<string>? entries = null;
            try
            {
                using var reader = new StreamReader(context.Request.Body);
                var body = await reader.ReadToEndAsync(context.RequestAborted);
                if (body.Length > MaxBody || JsonNode.Parse(body) is not JsonObject json || !json.ContainsKey("entries")) return BadBody(context, audit);
                if (json["entries"] is JsonArray array)
                {
                    entries = [];
                    foreach (var item in array)
                    {
                        if (item is not JsonValue value || !value.TryGetValue<string>(out var text)) return BadBody(context, audit);
                        entries.Add(text);
                    }
                }
                else if (json["entries"] is not null) return BadBody(context, audit);
            }
            catch (JsonException) { return BadBody(context, audit); }

            try
            {
                lock (gateLock) gate.Replace(OutboundSettings.Write(settingsFile, entries));
            }
            catch (OutboundSettingsException ex)
            {
                audit(context, AuditEvent.Refused, new { status = 400, reason = ex.Message });
                return Error(400, ex.Message);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                audit(context, AuditEvent.Failed, new { status = 503, reason = ex.GetType().Name });
                return Error(503, $"The list could not be written to {Path.GetFileName(settingsFile)}: {ex.Message}");
            }

            audit(context, AuditEvent.Ok, new { restricted = entries is not null, entries = entries?.Count });
            return Results.Json(Describe(gate, settingsFile));
        });
    }

    private static JsonObject Describe(OutboundGate gate, string settingsFile)
    {
        var configured = gate.Configured;
        return new JsonObject
        {
            ["file"] = Path.GetFileName(settingsFile),
            ["restricted"] = configured.Restricted,
            ["entries"] = configured.Restricted ? new JsonArray([.. configured.Entries.Select(e => (JsonNode?)JsonValue.Create(e))]) : null,
            ["additions"] = new JsonArray([.. gate.Additions.Select(a => (JsonNode?)new JsonObject { ["reason"] = a.Reason, ["destination"] = a.Destination.ToString() })]),
        };
    }

    private static IResult BadBody(HttpContext context, Audit audit)
    {
        audit(context, AuditEvent.Refused, new { status = 400, reason = "the body is not a list of entries" });
        return Error(400, "The body is {\"entries\": [\"https://api.nuget.org\", ...]}, or {\"entries\": null} to allow every destination.");
    }

    private static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
}

/// <summary>Writes a service's outbound refusals to the <c>audit</c> module of its state, as the service itself: the verb <c>outbound.refused</c>, the destination as the target and the operation in the detail.</summary>
public sealed class StateOutboundAudit(AuditLog log, string serviceActor) : IOutboundAudit
{
    public const string Verb = "outbound.refused";

    public void Refused(OutboundRefusal refusal) =>
        log.Record(new AuditEvent("system", serviceActor, Verb, AuditEvent.Refused, TargetKind: "destination",
            TargetId: new OutboundDestination(refusal.Host, refusal.Port).ToString(), Detail: JsonSerializer.Serialize(new { operation = refusal.Operation, service = refusal.Service })));
}
