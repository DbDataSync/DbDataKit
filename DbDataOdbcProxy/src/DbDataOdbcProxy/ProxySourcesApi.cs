using System.Text.Json;
using System.Text.Json.Serialization;
using DbDataKit.Connections.Api;
using DbDataKit.Connectors;
using DbDataKit.OdbcProxy;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DbDataOdbcProxy;

/// <summary>
/// The proxy's audit: <c>audit.log</c> in its data folder, one JSON line per entry (<see cref="FileAuditLog"/>). It holds each change a console made to
/// the sources, as the person the console named; each call of an operation on the proxy's failures and log that reads one or sets a level, as the person
/// (<see cref="Operations"/>); and each call a caller with a good credential made for a source: the console that signed the
/// credential, the group it names (the calling service), the credential's id, the source, the call, the run or person the caller reads for and how it
/// ended. Never a statement, a value or a login.
/// Design: docs/odbc-proxy.md#its-audit
/// </summary>
public sealed class ProxyAudit(string directory) : IOdbcProxyAudit
{
    public const string FileName = "audit.log";

    public FileAuditLog Log { get; } = new(Path.Combine(directory, FileName));

    /// <summary>
    /// The record of the proxy's operations (<c>failure show</c>, <c>log search</c>, <c>log-level set</c>, <c>log-level clear</c>) in this audit, in the shape of the other services'
    /// management audit: the person and the console the token names, the operation as <c>log-level.set</c>, the logger, the level and the time.
    /// </summary>
    public DbDataKit.Operations.IOperationAudit Operations(IHttpContextAccessor http) => new ServerOperationAudit(Log, http);

    public void Record(OdbcProxyRead read)
    {
        ArgumentNullException.ThrowIfNull(read);
        // the caller is the trusted suite peer its certificate names: its suite name, its kind and group, and its instance
        Log.Append(new AuditEntry(read.At, read.Caller.Peer, $"{read.Caller.Kind}/{read.Caller.Group}", read.Caller.Group ?? "", null, false, "source." + read.Call, read.Caller.Source,
            read.Outcome, "peer:" + read.Caller.Instance, read.OnBehalfOf is null ? null : "for " + read.OnBehalfOf));
    }
}

/// <summary>
/// The sources on the proxy's management API, which the console calls through its relay as the signed-in person:
/// <c>GET /api/v1/sources</c> and <c>GET /api/v1/sources/{name}</c> for a viewer; <c>PUT</c> and <c>DELETE</c> of a source and
/// <c>POST /api/v1/sources/{name}/test</c> for an administrator; <c>GET /api/v1/audit</c> for an administrator. Each change and each refusal of a
/// change is recorded in the proxy's audit as the person the console named.
/// Design: docs/odbc-proxy.md#its-sources
/// </summary>
public static class ProxySourcesApi
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>The body of a change: <c>{"connection_string": ..., "version": ..., "logins": {"secret:dbdatakit:proxy:source:sales": "..."}}</c>.</summary>
    private sealed record WriteBody(
        [property: JsonPropertyName("connection_string")] string? ConnectionString,
        [property: JsonPropertyName("version")] string? Version,
        [property: JsonPropertyName("logins")] Dictionary<string, string>? Logins);

    [DbDataKit.Failures.FailureEdge("the proxy's source routes")]
    public static void MapProxySources(this WebApplication app, ProxySources sources, ProxyAudit audit, TimeProvider? clock = null, Action? changed = null)
    {
        clock ??= TimeProvider.System;

        app.MapGet("/api/v1/sources", async (HttpContext context) =>
            Allowed(context, ServerRole.Viewer) is { } refused ? refused : Results.Json(new { sources = (await sources.ListAsync(context.RequestAborted)).Select(View) }, Json));

        app.MapGet("/api/v1/sources/{name}", async (HttpContext context, string name) =>
            Allowed(context, ServerRole.Viewer) is { } refused ? refused
            : await sources.GetAsync(name, context.RequestAborted) is { } view ? Results.Json(View(view), Json)
            : Problem(404, $"The proxy has no source '{name}'."));

        app.MapPut("/api/v1/sources/{name}", async (HttpContext context, string name) =>
        {
            if (Allowed(context, ServerRole.Admin) is { } refused) return Record(context, "source.write", name, "refused", refused);
            WriteBody? body;
            try { body = await JsonSerializer.DeserializeAsync<WriteBody>(context.Request.Body, Json, context.RequestAborted); }
            catch (JsonException ex) { return Problem(400, "The body is not a source: " + ex.Message); }
            if (body is null) return Problem(400, "The body is empty; send the source's connection_string.");
            try
            {
                var view = await sources.WriteAsync(name, new ProxySourceWrite(body.ConnectionString, body.Version, body.Logins), context.RequestAborted, AuthorOf(context));
                return Record(context, "source.write", name, "ok", Results.Json(View(view), Json));
            }
            catch (ProxySourceRefusedException ex)
            {
                return Record(context, "source.write", name, "refused", Problem(ex.Status, ex.Message));
            }
        });

        app.MapDelete("/api/v1/sources/{name}", async (HttpContext context, string name) =>
        {
            if (Allowed(context, ServerRole.Admin) is { } refused) return Record(context, "source.delete", name, "refused", refused);
            return await sources.DeleteAsync(name, context.RequestAborted, AuthorOf(context))
                ? Record(context, "source.delete", name, "ok", Results.NoContent())
                : Problem(404, $"The proxy has no source '{name}'.");
        });

        // signs in with the source's login and reads what its database says about itself: the product and version, or the classified failure
        app.MapPost("/api/v1/sources/{name}/test", async (HttpContext context, string name) =>
        {
            if (Allowed(context, ServerRole.Admin) is { } refused) return Record(context, "source.test", name, "refused", refused);
            try
            {
                if (sources.Find(name) is not { } source) return Problem(404, $"The proxy has no source '{name}'.");
                await using var connection = await DatabaseConnector.OpenAsync(source.Context, source.Provider, cancellationToken: context.RequestAborted);
                var facts = await DatabaseConnector.ReadServerFactsAsync(connection, context.RequestAborted);
                return Record(context, "source.test", name, "ok", Results.Json(new { ok = true, product = facts.ProductName, version = facts.ProductVersion }, Json));
            }
            catch (Exception ex) when (ex is ConnectionApiException or DbDataKit.Connections.ConnectionFailureException or DbDataKit.Connections.ConnectionPolicyException)
            {
                // the edge of a source's test: the caller gets the classified kind and the failure's id; the driver's words, which can hold values, are in the proxy's log and the detail
                var detail = DbDataKit.Failures.FailureLog.Fail(app.Logger, ex, $"the test of the source '{name}'",
                    app.Services.GetService<DbDataKit.Failures.IFailureDetails>(), Microsoft.Extensions.Logging.LogLevel.Warning);
                var (kind, code, message) = ex switch
                {
                    // the proxy's own words for a login it does not hold or a file that does not load name no value
                    ConnectionApiException { Failure.Code: "login-missing" or "source-invalid" } own => (own.Failure.Kind.ToString().ToLowerInvariant(), own.Failure.Code, own.Message),
                    ConnectionApiException api => (api.Failure.Kind.ToString().ToLowerInvariant(), api.Failure.Code, ConnectionApiFailure.TextFor(api.Failure.Kind)),
                    DbDataKit.Connections.ConnectionFailureException failed => (failed.Failure.Kind.ToString().ToLowerInvariant(), failed.Failure.Code, failed.Failure.PublicMessage),
                    _ => ("policy", "policy", ex.Message),
                };
                return Record(context, "source.test", name, "failed: " + kind, Results.Json(new { ok = false, kind, code, message = $"{message} (failure {detail.Id})", failure = detail.Id }, Json));
            }
        });

        // the proxy's copy of its configuration folder in the console's configuration repository: the console reads what changed and sends the folder back, as itself, an administrator
        app.MapMethods(DbDataKit.Config.Git.ConfigCopyApi.Route, ["GET", "PUT"], async (HttpContext context) =>
        {
            var method = context.Request.Method;
            if (Allowed(context, ServerRole.Admin) is { } refused) return method == "PUT" ? Record(context, DbDataKit.Config.Git.ConfigCopyApi.ApplyVerb, ProxySources.FolderName + "/", "refused", refused) : refused;
            string? body = null;
            if (method == "PUT")
                using (var reader = new StreamReader(context.Request.Body)) body = await reader.ReadToEndAsync(context.RequestAborted);
            var (status, answer) = DbDataKit.Config.Git.ConfigCopyApi.Handle(sources.Copy, method, body, ProxySources.Check, _ => changed?.Invoke());
            // a source the console's configuration folder removed takes its logins out of the store with it
            if (method == "PUT" && status == 200) await sources.ForgetLoginsOfRemovedSourcesAsync(context.RequestAborted);
            var result = Results.Json(answer, statusCode: status);
            return method == "PUT" ? Record(context, DbDataKit.Config.Git.ConfigCopyApi.ApplyVerb, ProxySources.FolderName + "/", status == 200 ? "ok" : "refused", result) : result;
        });

        app.MapGet("/api/v1/audit", (HttpContext context, int? limit) =>
            Allowed(context, ServerRole.Admin) is { } refused ? refused
            : Results.Json(new { entries = audit.Log.Read(Math.Clamp(limit ?? 100, 1, 1000)) }, Json));

        IResult Record(HttpContext context, string command, string name, string outcome, IResult result)
        {
            if (context.ManagementTokenOrNull() is { } token) audit.Log.Append(ManagementIdentity.Entry(token, command, name, outcome, clock.GetUtcNow()));
            return result;
        }
    }

    // the name a change made through the console is recorded under, for the console's repository
    private static DbDataKit.Config.Git.GitAuthor? AuthorOf(HttpContext context) =>
        context.ManagementTokenOrNull() is { } token && ManagementIdentity.CommitAuthor(token) is var (name, email) ? new DbDataKit.Config.Git.GitAuthor(name, email) : null;

    private static object View(ProxySourceView view) => new
    {
        name = view.Name, version = view.Version, connection_string = view.ConnectionString, valid = view.Valid, problems = view.Problems,
        logins = view.Logins.Select(l => new { reference = l.Reference, held = l.Held }),
    };

    /// <summary>Null when the console's token holds <paramref name="needed"/>; else the refusal, naming the role.</summary>
    private static IResult? Allowed(HttpContext context, ServerRole needed)
    {
        if (context.ManagementTokenOrNull() is not { } token) return Problem(401, "A console's token is needed.");
        var decision = ManagementAuthorization.Authorize(token, needed);
        return decision.Allowed ? null : Problem(403, $"This needs the {ServerRoles.Name(needed)} role on the proxy: {decision.Reason}.");
    }

    private static IResult Problem(int status, string message) => Results.Json(new { error = message }, Json, statusCode: status);
}
