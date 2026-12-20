using System.Text.Json;
using System.Text.Json.Nodes;
using System.Data.Common;
using DbDataKit.Outbound;
using DbDataKit.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DbDataKit.Web.Trust;

/// <summary>What <see cref="OutboundApi"/> needs from its service.</summary>
public sealed class OutboundApiOptions
{
    /// <summary>Whether the caller holds the role (<see cref="ServerRole.Viewer"/> to read, <see cref="ServerRole.Admin"/> to change).</summary>
    public required Func<HttpContext, ServerRole, bool> Allowed { get; init; }

    /// <summary>Where each change and refusal is recorded.</summary>
    public required OutboundApi.Audit Audit { get; init; }

    /// <summary>Stores the group's list (null: every destination) for the caller of the request and returns it; a wrong entry throws <see cref="OutboundSettingsException"/>.</summary>
    public required Func<HttpContext, IReadOnlyList<string>?, OutboundList> Save { get; init; }

    /// <summary>The service's connections that a list leaves out or whose secret does not match; null when the service has none to check.</summary>
    public Func<OutboundList, IReadOnlyList<OutboundConnectionProblem>>? Connections { get; init; }

    /// <summary>Called after a change was stored and the gate uses it (the service checks its connections again).</summary>
    public Action? Changed { get; init; }
}

/// <summary>
/// The outbound list of a server's group on its management API, for its settings screen:
/// <list type="bullet">
/// <item><c>GET {prefix}/outbound</c> (viewer): <c>{"restricted", "entries", "additions", "connections"}</c>. <c>entries</c> is the group's list, null when it has none (every destination); <c>additions</c> are the
/// destinations this instance added for its own work (<c>{"reason", "destination"}</c>); <c>connections</c> are the service's connections the list leaves out or whose secret does not match.</item>
/// <item><c>POST {prefix}/outbound/check</c> (administrator), body <c>{"entries": [...]}</c>: the connections that list would cut off (<c>{"cut_off": [...]}</c>), nothing stored.</item>
/// <item><c>PUT {prefix}/outbound</c> (administrator), body <c>{"entries": [...], "confirm": true}</c>, or <c>{"entries": null}</c> for every destination: the entries are checked, stored as the group's list and
/// used at once. 400 names an entry that is not valid; 409 lists the connections the list would cut off when <c>confirm</c> is not set. Nothing is stored in either case.</item>
/// </list>
/// Each change and each refusal is told to <c>audit</c> with the outcome and the number of entries.
/// </summary>
public static class OutboundApi
{
    private const int MaxBody = 64 * 1024;

    /// <summary>What the API tells the host's audit: the outcome (<c>ok</c>, <c>refused</c>, <c>failed</c>) and the words.</summary>
    public delegate void Audit(HttpContext context, string outcome, object detail);

    /// <summary>The verb a change of the list is audited as.</summary>
    public const string SetVerb = OutboundCommand.SetVerb;

    public static void Map(IEndpointRouteBuilder app, string prefix, OutboundGate gate, OutboundApiOptions options)
    {
        var path = $"{prefix.TrimEnd('/')}/outbound";
        var gateLock = new Lock();

        app.MapGet(path, (HttpContext context) =>
            options.Allowed(context, ServerRole.Viewer) ? Results.Json(Describe(gate, options)) : Error(403, "This needs the viewer role."));

        app.MapPost($"{path}/check", async (HttpContext context) =>
        {
            if (!options.Allowed(context, ServerRole.Admin)) return Error(403, "This needs the admin role.");
            var (ok, entries) = await ReadAsync(context);
            if (!ok) return BadBody(context, options.Audit, audit_: false);
            try
            {
                var candidate = entries is null ? OutboundList.Unrestricted : OutboundList.Parse(entries, GroupOutboundList.Source);
                return Results.Json(new JsonObject { ["cut_off"] = Problems(options.Connections?.Invoke(candidate) ?? []) });
            }
            catch (OutboundSettingsException ex) { return Error(400, ex.Message); }
        });

        app.MapPut(path, async (HttpContext context) =>
        {
            if (!options.Allowed(context, ServerRole.Admin))
            {
                options.Audit(context, AuditEvent.Refused, new { status = 403, reason = "the role is not enough" });
                return Error(403, "This needs the admin role.");
            }

            var (ok, entries, confirm) = await ReadWithConfirmAsync(context);
            if (!ok) return BadBody(context, options.Audit, audit_: true);
            OutboundList candidate;
            try { candidate = entries is null ? OutboundList.Unrestricted : OutboundList.Parse(entries, GroupOutboundList.Source); }
            catch (OutboundSettingsException ex)
            {
                options.Audit(context, AuditEvent.Refused, new { status = 400, reason = ex.Message });
                return Error(400, ex.Message);
            }

            var cut = options.Connections?.Invoke(candidate) ?? [];
            if (cut.Count > 0 && !confirm)
            {
                options.Audit(context, AuditEvent.Refused, new { status = 409, reason = "the list would cut off connections", cut_off = cut.Select(c => c.Connection).ToArray() });
                return Results.Json(new JsonObject
                {
                    ["error"] = $"This list would cut off {cut.Count} connection{(cut.Count == 1 ? "" : "s")} of the service: {string.Join(", ", cut.Select(c => c.Connection))}. Confirm to save it anyway.",
                    ["cut_off"] = Problems(cut),
                }, statusCode: 409);
            }

            try
            {
                lock (gateLock) gate.Replace(options.Save(context, entries));
            }
            catch (OutboundSettingsException ex)
            {
                options.Audit(context, AuditEvent.Refused, new { status = 400, reason = ex.Message });
                return Error(400, ex.Message);
            }
            catch (Exception ex) when (ex is DbException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                options.Audit(context, AuditEvent.Failed, new { status = 503, reason = ex.GetType().Name });
                return Error(503, $"The list could not be stored: {ex.Message}");
            }

            options.Changed?.Invoke();
            options.Audit(context, AuditEvent.Ok, new { restricted = entries is not null, entries = entries?.Count, cut_off = cut.Select(c => c.Connection).ToArray() });
            return Results.Json(Describe(gate, options));
        });
    }

    private static async Task<(bool Ok, List<string>? Entries)> ReadAsync(HttpContext context)
    {
        var (ok, entries, _) = await ReadWithConfirmAsync(context);
        return (ok, entries);
    }

    private static async Task<(bool Ok, List<string>? Entries, bool Confirm)> ReadWithConfirmAsync(HttpContext context)
    {
        try
        {
            using var reader = new StreamReader(context.Request.Body);
            var body = await reader.ReadToEndAsync(context.RequestAborted);
            if (body.Length > MaxBody || JsonNode.Parse(body) is not JsonObject json || !json.ContainsKey("entries")) return (false, null, false);
            var confirm = json["confirm"] is JsonValue c && c.TryGetValue<bool>(out var yes) && yes;
            if (json["entries"] is null) return (true, null, confirm);
            if (json["entries"] is not JsonArray array) return (false, null, false);
            var entries = new List<string>();
            foreach (var item in array)
            {
                if (item is not JsonValue value || !value.TryGetValue<string>(out var text)) return (false, null, false);
                entries.Add(text);
            }

            return (true, entries, confirm);
        }
        catch (JsonException) { return (false, null, false); }
    }

    private static JsonArray Problems(IEnumerable<OutboundConnectionProblem> problems) =>
        new([.. problems.Select(p => (JsonNode?)new JsonObject { ["connection"] = p.Connection, ["destination"] = p.Destination, ["problem"] = p.Problem })]);

    private static JsonObject Describe(OutboundGate gate, OutboundApiOptions options)
    {
        var configured = gate.Configured;
        return new JsonObject
        {
            ["restricted"] = configured.Restricted,
            ["entries"] = configured.Restricted ? new JsonArray([.. configured.Entries.Select(e => (JsonNode?)JsonValue.Create(e))]) : null,
            ["additions"] = new JsonArray([.. gate.Additions.Select(a => (JsonNode?)new JsonObject { ["reason"] = a.Reason, ["destination"] = a.Destination.ToString() })]),
            ["connections"] = Problems(options.Connections?.Invoke(gate.List) ?? []),
        };
    }

    private static IResult BadBody(HttpContext context, Audit audit, bool audit_)
    {
        if (audit_) audit(context, AuditEvent.Refused, new { status = 400, reason = "the body is not a list of entries" });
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
            TargetId: new OutboundDestination(refusal.Host, refusal.Port).ToString(),
            Detail: JsonSerializer.Serialize(new { operation = refusal.Operation, service = refusal.Service, stored = refusal.Stored })));
}
