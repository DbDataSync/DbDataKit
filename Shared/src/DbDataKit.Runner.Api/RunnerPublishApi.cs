using System.Globalization;
using System.Text.Json.Nodes;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;

namespace DbDataKit.Runner.Api;

/// <summary>
/// The publish API of a runner (plan 30 section 4, plan 28a R16), on the management API beside <see cref="RunnerApi"/>:
/// <list type="bullet">
/// <item><c>HEAD /api/v1/artifacts/{sha256}</c>: 200 when the file is stored, 404 when not. <c>PUT</c> uploads it, streamed; refused (400) when the hash of the bytes is not the one named, naming both; 413 past the size cap.</item>
/// <item><c>PUT /api/v1/definitions/integration/{name}</c>: publish. Body: <c>manifest</c> (package/1 YAML), <c>artifacts</c> (<c>path</c>, <c>sha256</c>, <c>size</c>, <c>media_type</c>), <c>depends_on</c>, <c>channel</c>, <c>mode</c> (<c>serve</c> or <c>stage</c>), <c>expected_version</c>, <c>note</c>, <c>signature</c>.</item>
/// <item><c>POST /api/v1/definitions/integration/{name}/activate|switch|rollback|retire</c>: body <c>channel</c> and <c>expected_version</c> (switch also <c>version</c>).</item>
/// <item><c>PUT /api/v1/bindings/{channel}/integration/{name}</c>: body <c>slots</c> (slot to what it is bound to), optional <c>expected_revision</c>.</item>
/// <item><c>GET /api/v1/definitions</c>: every channel the group holds packages or bindings under. <c>GET /api/v1/definitions/integration[/{name}]</c>; <c>GET</c> and <c>PUT /api/v1/settings[/require_signatures|/require_trial_run|/channels|/limits]</c>.</item>
/// </list>
/// <b>Who.</b> A publisher (the role Publisher of a paired server client, with the owner rules of <see cref="OwnerScope"/>) uploads, publishes, stages and binds packages it created; it cannot change one another client or an administrator
/// made. A viewer reads. An administrator does everything and activates, switches, rolls back and retires. A refused call is audited (<see cref="RunnerPublishing.AuditRefused"/>) and answers 403.
/// </summary>
public static partial class RunnerPublishApi
{
    private const int MaxJsonBytes = 4 * 1024 * 1024;

    /// <summary>Every call, for a host that pairs clients and reads their tokens (<c>dbdatakit-runner</c>).</summary>
    public static void Map(IEndpointRouteBuilder app, RunnerPublishing publishing)
    {
        MapReadAndLifecycle(app, publishing, "/api/v1", RunnerCallers.TokenResolver);
        MapWrite(app, publishing, "/api/v1", RunnerCallers.TokenResolver);
    }

    private static IResult? Deny(RunnerCaller caller, ServerRole needed, RunnerPublishing? publishing = null, string? verb = null, string? targetKind = null, string? targetId = null)
    {
        var decision = caller.Authorize(needed);
        if (decision.Allowed) return null;
        if (publishing is not null && verb is not null) publishing.AuditRefused(verb, caller.Actor, targetKind ?? "package", targetId ?? "-", decision.Reason ?? "the role is not enough");
        return Error(403, $"This needs the {decision.Needed.ToString().ToLowerInvariant()} role.");
    }

    /// <summary>The caller as the shared API sees it, for the Runner's operations, which publish through the same API as the routes (<see cref="RunnerOperations"/>).</summary>
    internal static DbDataKit.State.Api.DefinitionsCaller SharedCaller(RunnerCaller caller) => Shared(caller);

    /// <summary>The caller as the shared API sees it: a paired client's token carries its id, which the owner rules read; a person signed in to a console (no token) is an administrator or reads, and has no publisher role to use.</summary>
    private static DbDataKit.State.Api.DefinitionsCaller Shared(RunnerCaller caller) =>
        new(caller.Actor.Id, caller.Roles.HasFlag(ServerRole.Admin), caller.Token is not null && caller.Roles.HasFlag(ServerRole.Publisher), ServerRoles.Allows(caller.Roles, ServerRole.Viewer), caller.Token is { } token ? OwnerScope.Stamp(token) : null) { Context = caller };

    /// <summary>
    /// Hands a call to the shared API (<see cref="RunnerPublishing.Api"/>), which holds the roles, the owner rules and, for <c>integration</c>, the runner's rules as a kind hook (<see cref="IntegrationKindHook"/>); <paramref name="route"/> is relative to <c>/api/v1</c>.
    /// A life-cycle call may name its channel in the query.
    /// </summary>
    private static async Task<IResult> Forward(RunnerPublishing publishing, HttpContext context, RunnerCaller caller, string method, string route, bool hasBody = true, bool optionalBody = false)
    {
        string? text = null;
        if (hasBody)
        {
            if (context.Request.ContentLength is > MaxJsonBytes) return Error(413, $"The body is larger than {MaxJsonBytes / (1024 * 1024)} MB.");
            using var reader = new StreamReader(context.Request.Body);
            text = await reader.ReadToEndAsync(context.RequestAborted);
            if (text.Length > MaxJsonBytes) return Error(413, $"The body is larger than {MaxJsonBytes / (1024 * 1024)} MB.");
            if (string.IsNullOrWhiteSpace(text) && !optionalBody) return Error(400, "The body is a JSON object.");
            if (optionalBody && Text(context.Request.Query["channel"]) is { } queried)
            {
                JsonObject? json = null;
                try { json = string.IsNullOrWhiteSpace(text) ? [] : JsonNode.Parse(text) as JsonObject; }
                catch (System.Text.Json.JsonException) { }
                if (json is not null && json["channel"] is null)
                {
                    json["channel"] = queried;
                    text = json.ToJsonString();
                }
            }
        }

        var result = await publishing.Api.HandleAsync(method, route, text, Shared(caller), context.RequestAborted);
        return Results.Json(result.Body, statusCode: result.Status);
    }

    /// <summary>A route handler that answers with the result of <paramref name="handler"/>: a lambda of only the context that returns a task of a result would be taken for a request delegate, which drops the result and answers an empty 200 (ASP0016).</summary>
    private static Delegate Handler(Func<HttpContext, Task<IResult>> handler) => handler;

    private static string Esc(string part) => Uri.EscapeDataString(part);


    /// <summary>
    /// The calls that upload, publish, bind and set (<c>HEAD</c> and <c>PUT artifacts</c>, <c>PUT definitions</c>, <c>PUT bindings</c>, the trust store's keys, <c>PUT settings/require_signatures</c>) under <paramref name="prefix"/>, for whoever <paramref name="callerOf"/> says is calling.
    /// A paired client with a token keeps the owner rules of <see cref="OwnerScope"/>; a person signed in to a console (no token) is an administrator, who is not limited by owner, or reads, and a reader publishes nothing. The calls are the shared API's
    /// (<see cref="DbDataKit.State.Api.DefinitionsApi"/>) with the runner's rules as the hook of the <c>integration</c> kind.
    /// </summary>
    public static void MapWrite(IEndpointRouteBuilder app, RunnerPublishing publishing, string prefix, RunnerCallerResolver callerOf)
    {
        var root = prefix.TrimEnd('/');
        app.MapMethods($"{root}/artifacts/{{sha256}}", ["HEAD"], (string sha256, HttpContext context) =>
        {
            var effective = callerOf(context).Roles;
            if (!effective.HasFlag(ServerRole.Publisher) && !ServerRoles.Allows(effective, ServerRole.Viewer)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            return publishing.HasArtifact(sha256) ? Results.Ok() : Results.NotFound();
        });

        // a stored file by hash, for a promotion to another group (plan 30 PB06): the same callers that may ask whether the runner has it
        app.MapGet($"{root}/artifacts/{{sha256}}", (string sha256, HttpContext context) =>
        {
            var effective = callerOf(context).Roles;
            if (!effective.HasFlag(ServerRole.Publisher) && !ServerRoles.Allows(effective, ServerRole.Viewer)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            return publishing.Api.OpenArtifact(sha256) is { } stream ? Results.Stream(stream, "application/octet-stream") : Results.NotFound();
        });

        app.MapPut($"{root}/artifacts/{{sha256}}", async (string sha256, HttpContext context) =>
        {
            var caller = callerOf(context);
            if (context.Request.ContentLength is { } length && length > publishing.MaxArtifactBytes)
                return Error(413, $"The file named {sha256} is {length} bytes, more than the cap of {publishing.MaxArtifactBytes}.");
            context.Features.Get<IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize = publishing.MaxArtifactBytes;
            var media = context.Request.ContentType is { Length: > 0 } type && !type.StartsWith("application/octet-stream", StringComparison.OrdinalIgnoreCase) ? type : null;
            try
            {
                var stored = await publishing.Api.StoreArtifactAsync(sha256, context.Request.Body, media, Shared(caller), context.RequestAborted);
                return Results.Json(stored.Body, statusCode: stored.Status);
            }
            catch (Microsoft.AspNetCore.Http.BadHttpRequestException ex) when (ex.StatusCode == 413) { return Error(413, $"The file named {sha256} is larger than the cap of {publishing.MaxArtifactBytes} bytes."); }
        }).DisableRequestTimeout();

        // every kind the runner takes: packages, and the agents and skills a package depends on (an agent's model slot is bound like a package's slot)
        foreach (var kind in RunnerPackages.KindNames)
        {
            app.MapPut($"{root}/definitions/{kind}/{{name}}", (string name, HttpContext context) =>
                Forward(publishing, context, callerOf(context), "PUT", $"definitions/{kind}/{Esc(name)}"));

            app.MapPut($"{root}/bindings/{{channel}}/{kind}/{{name}}", (string channel, string name, HttpContext context) =>
                Forward(publishing, context, callerOf(context), "PUT", $"bindings/{Esc(channel)}/{kind}/{Esc(name)}"));

            app.MapDelete($"{root}/bindings/{{channel}}/{kind}/{{name}}/{{slot}}", (string channel, string name, string slot, HttpContext context) =>
                Forward(publishing, context, callerOf(context), "DELETE", $"bindings/{Esc(channel)}/{kind}/{Esc(name)}/{Esc(slot)}", hasBody: false));
        }

        app.MapPut($"{root}/settings/require_trial_run", async (HttpContext context) =>
        {
            if (Deny(callerOf(context), ServerRole.Admin, publishing, RunnerPublishing.SettingVerb, "setting", RunnerPublishing.RequireTrialRunSetting) is { } denied) return denied;
            var body = await ReadBodyAsync(context);
            if (body.Error is { } bad) return bad;
            if (body.Json!["value"] is not JsonValue v || !v.TryGetValue<bool>(out var value)) return Error(400, "The body is {\"value\": true} or {\"value\": false}.");
            return Setting(() => publishing.SetRequireTrialRun(value, callerOf(context).Actor), new JsonObject { [RunnerPublishing.RequireTrialRunSetting] = value });
        });

        // the channels the group serves, in its runner.yaml: each instance reads them at its start
        app.MapPut($"{root}/settings/channels", async (HttpContext context) =>
        {
            if (Deny(callerOf(context), ServerRole.Admin, publishing, RunnerPublishing.SettingVerb, "setting", RunnerPublishing.ChannelsSetting) is { } denied) return denied;
            var body = await ReadBodyAsync(context);
            if (body.Error is { } bad) return bad;
            if (body.Json!["value"] is not JsonArray items || items.Any(i => i is not JsonValue v || !v.TryGetValue<string>(out _)))
                return Error(400, "The body is {\"value\": [\"prod\", \"dev\"]}: the channels' names.");
            var channels = items.Select(i => i!.GetValue<string>().Trim()).ToList();
            return Setting(() => publishing.SetChannels(channels, callerOf(context).Actor), new JsonObject { [RunnerPublishing.ChannelsSetting] = new JsonArray([.. channels.Select(c => (JsonNode)c)]) });
        });

        // the tasks' limits, in its runner.yaml: the default, the ceiling and a package's own ceiling, read at the start of each run
        app.MapPut($"{root}/settings/limits", async (HttpContext context) =>
        {
            if (Deny(callerOf(context), ServerRole.Admin, publishing, RunnerPublishing.SettingVerb, "setting", RunnerPublishing.LimitsSetting) is { } denied) return denied;
            var body = await ReadBodyAsync(context);
            if (body.Error is { } bad) return bad;
            DbDataKit.Runner.Execution.GroupLimits limits;
            try { limits = LimitsOf(body.Json!["value"]); }
            catch (DbDataKit.Web.Trust.GroupConfigException ex) { return Error(400, ex.Message); }
            return Setting(() => publishing.SetLimits(limits, callerOf(context).Actor), new JsonObject { [RunnerPublishing.LimitsSetting] = LimitsJson(limits) });
        });

        // a version of a package that is not written for hosted connections runs outside the sandbox in one channel once an administrator allows it there:
        // PUT {"package", "channel", "version", "confirm": true, "note"} allows it; {"package", "channel", "version", "revoke": true} takes it back. Written into the channel's binding of the package.
        app.MapPut($"{root}/run-without-sandbox", async (HttpContext context) =>
        {
            var caller = callerOf(context);
            if (Deny(caller, ServerRole.Admin, publishing, RunnerPublishing.AllowUnsandboxedVerb, "package", "-") is { } denied) return denied;
            var body = await ReadBodyAsync(context);
            if (body.Error is { } bad) return bad;
            var json = body.Json!;
            if (Text(json, "package") is not { } package || Text(json, "channel") is not { } channel || json["version"] is not JsonValue v || !v.TryGetValue<int>(out var version))
                return Error(400, "The body is {\"package\": \"orders\", \"channel\": \"test\", \"version\": 4, \"confirm\": true, \"note\": \"...\"}, or with \"revoke\": true in place of confirm.");
            try
            {
                if (json["revoke"] is JsonValue r && r.TryGetValue<bool>(out var revoke) && revoke)
                    return publishing.RevokeUnsandboxed(package, channel, version, caller.Actor)
                        ? Results.Json(new JsonObject { ["package"] = package, ["channel"] = channel, ["version"] = version, ["revoked"] = true })
                        : Error(404, $"Version {version} of '{package}' is not allowed to run without the sandbox in '{channel}'.");
                var grant = publishing.AllowUnsandboxed(package, channel, version, Text(json, "note"), json["confirm"] is JsonValue c && c.TryGetValue<bool>(out var yes) && yes, caller.Actor);
                return Results.Json(new JsonObject
                {
                    ["package"] = package, ["channel"] = channel, ["version"] = version, ["allowed_by"] = grant.By, ["allowed_at"] = grant.At.UtcDateTime.ToString("O"), ["note"] = grant.Note,
                });
            }
            catch (RunnerPublishException ex) { return Error(ex.Status, ex.Message); }
            catch (InvalidDataException ex) { return Error(409, ex.Message); }
        });

        app.MapPut($"{root}/settings/require_signatures", async (HttpContext context) =>
        {
            if (Deny(callerOf(context), ServerRole.Admin, publishing, RunnerPublishing.SettingVerb, "setting", RunnerPublishing.RequireSignaturesSetting) is { } denied) return denied;
            var body = await ReadBodyAsync(context);
            if (body.Error is { } bad) return bad;
            if (body.Json!["value"] is not JsonValue v || !v.TryGetValue<bool>(out var value)) return Error(400, "The body is {\"value\": true} or {\"value\": false}.");
            return Setting(() => publishing.SetRequireSignatures(value, callerOf(context).Actor), new JsonObject { [RunnerPublishing.RequireSignaturesSetting] = value });
        });
    }

    // a change of the group's settings file: a runner that keeps no copy (409), a value refused (400), or a file that does not read (409, naming it and the line)
    private static IResult Setting(Action change, JsonObject answer)
    {
        try
        {
            change();
            return Results.Json(answer);
        }
        catch (RunnerPublishException ex) { return Error(ex.Status, ex.Message); }
        catch (DbDataKit.Web.Trust.GroupConfigException ex) { return Error(409, ex.Message); }
    }

    private const string LimitsShape = "The body is {\"value\": {\"default\": {\"timeout\": \"1h\", \"memory_mb\": 2048, \"cpu\": 1}, \"ceiling\": {...}, \"packages\": {\"nightly-load\": {\"memory_mb\": 8192}}}}; every part may be left out.";

    /// <summary>The limits of a body's <c>value</c>, checked as the file checks them.</summary>
    private static DbDataKit.Runner.Execution.GroupLimits LimitsOf(JsonNode? value)
    {
        if (value is not JsonObject section) throw new DbDataKit.Web.Trust.GroupConfigException(LimitsShape);
        var leaves = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string prefix, JsonNode? node)
        {
            if (node is null) return;
            if (node is not JsonObject values) throw new DbDataKit.Web.Trust.GroupConfigException(LimitsShape);
            foreach (var (name, limit) in values)
            {
                if (limit is null) continue;
                if (limit is not JsonValue v) throw new DbDataKit.Web.Trust.GroupConfigException(LimitsShape);
                leaves[prefix + "." + name] = v.TryGetValue<string>(out var text) ? text.Trim() : v.ToJsonString();
            }
        }
        foreach (var (key, node) in section)
        {
            switch (key)
            {
                case "default" or "ceiling": Add(key, node); break;
                case "packages" when node is JsonObject packages:
                    foreach (var (package, values) in packages) Add("packages." + package, values);
                    break;
                case "packages" when node is null: break;
                default: throw new DbDataKit.Web.Trust.GroupConfigException(LimitsShape);
            }
        }
        return RunnerGroupConfig.Limits(leaves, "the limits");
    }

    /// <summary>The limits as the API shows them: the timeout as a manifest writes it, the memory in MiB, the CPU in cores; a limit not set is left out.</summary>
    public static JsonObject LimitsJson(DbDataKit.Runner.Execution.GroupLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        return new JsonObject
        {
            ["default"] = ValuesJson(limits.Default),
            ["ceiling"] = ValuesJson(limits.Ceiling),
            ["packages"] = new JsonObject(limits.Packages.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)ValuesJson(p.Value)))),
        };
    }

    private static JsonObject ValuesJson(DbDataKit.Runner.Execution.LimitValues values)
    {
        var json = new JsonObject();
        if (values.Timeout is { } t) json["timeout"] = PackageManifestWriter.Duration(t);
        if (values.MemoryMb is { } m) json["memory_mb"] = m;
        if (values.Cpu is { } c) json["cpu"] = c;
        return json;
    }

    /// <summary>
    /// The read and life-cycle calls (list and describe the packages, <c>GET settings</c>, <c>GET trust</c>, activate, switch, rollback, retire and prune) under <paramref name="prefix"/>, for whoever <paramref name="caller"/> says is calling. The calls that
    /// upload, publish, bind and set are for publishing clients and are not here.
    /// </summary>
    public static void MapReadAndLifecycle(IEndpointRouteBuilder app, RunnerPublishing publishing, string prefix, RunnerCallerResolver caller)
    {
        var root = prefix.TrimEnd('/');
        // every channel the group's state holds packages or bindings under, which the console compares with the channels list
        app.MapGet($"{root}/definitions", Handler(context => Forward(publishing, context, caller(context), "GET", "definitions", hasBody: false)));

        foreach (var kind in RunnerPackages.KindNames)
        {
            app.MapGet($"{root}/definitions/{kind}", Handler(context => Forward(publishing, context, caller(context), "GET", $"definitions/{kind}", hasBody: false)));

            app.MapGet($"{root}/definitions/{kind}/{{name}}", (string name, HttpContext context) => Forward(publishing, context, caller(context), "GET", $"definitions/{kind}/{Esc(name)}", hasBody: false));

            // one version whole (manifest, files, signature), which a promotion to another group publishes there (plan 30 PB06)
            app.MapGet($"{root}/definitions/{kind}/{{name}}/versions/{{version}}", (string name, string version, HttpContext context) =>
                Forward(publishing, context, caller(context), "GET", $"definitions/{kind}/{Esc(name)}/versions/{Esc(version)}", hasBody: false));

            app.MapGet($"{root}/trust/{kind}", Handler(context => Forward(publishing, context, caller(context), "GET", $"trust/{kind}", hasBody: false)));

            app.MapPost($"{root}/definitions/{kind}/{{name}}/{{act}}", (string name, string act, HttpContext context) =>
                Forward(publishing, context, caller(context), "POST", $"definitions/{kind}/{Esc(name)}/{Esc(act)}", optionalBody: true));
        }

        // what a move of a package into a channel would break, without moving it: the console asks it before a move on a runner whose group is linked with Gateway groups, and checks the nodes those groups serve too
        app.MapPost($"{root}/definitions/{Kind}/{{name}}/compatibility", async (string name, HttpContext context) =>
        {
            if (Deny(caller(context), ServerRole.Viewer) is { } denied) return denied;
            var body = await ReadBodyAsync(context);
            if (body.Error is { } bad) return bad;
            try { return Results.Json(Compatibility(publishing, name, body.Json!)); }
            catch (RunnerPublishException ex) { return Error(ex.Status, ex.Message); } // recovery: a question the body does not ask rightly is answered with its status and words
        });

        // every kind the runner takes, with the publisher keys its policy names
        app.MapGet($"{root}/trust", Handler(context => Forward(publishing, context, caller(context), "GET", "trust", hasBody: false)));


        app.MapGet($"{root}/settings", (HttpContext context) =>
            Deny(caller(context), ServerRole.Viewer) is { } denied ? denied
                : Results.Json(new JsonObject
                {
                    [RunnerPublishing.RequireSignaturesSetting] = publishing.RequireSignatures, [RunnerPublishing.RequireTrialRunSetting] = publishing.RequireTrialRun,
                    [RunnerPublishing.ChannelsSetting] = new JsonArray([.. publishing.GroupChannels.Select(c => (JsonNode)c)]), ["max_artifact_bytes"] = publishing.MaxArtifactBytes,
                    [RunnerPublishing.LimitsSetting] = LimitsJson(publishing.GroupLimits), ["limits_built_in"] = ValuesJson(DbDataKit.Runner.Execution.GroupLimits.BuiltIn),
                }));
    }

    private const string Kind = RunnerPublishing.Kind;

    /// <summary>
    /// The answer of <c>POST definitions/integration/{name}/compatibility</c>: the body names the move as the move's own call does, <c>{"act": "publish", "channel", "manifest", "artifacts"}</c> (the files the runner holds already) or
    /// <c>{"act": "activate" | "switch" | "rollback", "channel", "version"}</c>, and the answer is the package's nodes before and after it (<c>before</c>, <c>after</c>, as a lineage document's <c>definitions</c>), the <c>findings</c> against the nodes
    /// of every channel the group serves, what could not be read (<c>problems</c>), and whether the version that would serve describes its nodes (<c>described</c>).
    /// </summary>
    private static JsonObject Compatibility(RunnerPublishing publishing, string name, JsonObject json)
    {
        var channel = Text(json, "channel") ?? DbDataKit.State.DefinitionStore.Production;
        if (DbDataKit.Dialect.ReleaseChannelNames.ChannelNameProblem(channel) is { } notChannel) throw new RunnerPublishException(400, notChannel);
        if (!Int(json, "version", out var version, out var problem)) throw new RunnerPublishException(400, problem!);
        var head = publishing.Publisher.Head(Kind, name, channel);
        var answer = Text(json, "act") switch
        {
            "publish" => Text(json, "manifest") is { } manifest
                ? publishing.CompatibilityOf(name, channel, manifest, json["artifacts"] is JsonArray files
                    ? [.. files.OfType<JsonObject>().Where(f => Text(f, "path") is not null && Text(f, "sha256") is not null).Select(f => new DbDataKit.State.ArtifactRef(Text(f, "path")!, Text(f, "sha256")!.ToLowerInvariant(), 0, null))]
                    : [])
                : throw new RunnerPublishException(400, "A publish names its manifest and artifacts, as the publish does."),
            "activate" => head?.Staged is { } staged ? publishing.CompatibilityOf(name, channel, staged) : DbDataKit.Runner.Deployments.CompatibilityAnswer.Nothing,
            "switch" => version is { } v ? publishing.CompatibilityOf(name, channel, v) : throw new RunnerPublishException(400, "A switch names its version."),
            "rollback" => head?.Previous is { } previous ? publishing.CompatibilityOf(name, channel, previous) : DbDataKit.Runner.Deployments.CompatibilityAnswer.Nothing,
            _ => throw new RunnerPublishException(400, "act is publish, activate, switch or rollback."),
        };
        return new JsonObject
        {
            ["name"] = name, ["channel"] = channel, ["described"] = answer.Described,
            ["before"] = DbDataKit.Lineage.LineageJson.WriteDefinitions(answer.Before), ["after"] = DbDataKit.Lineage.LineageJson.WriteDefinitions(answer.After),
            ["findings"] = DbDataKit.Lineage.CompatibilityJson.Write(answer.Findings),
            ["problems"] = new JsonArray([.. answer.Problems.Select(p => (JsonNode)JsonValue.Create(p)!)]),
        };
    }

    /// <summary>The route that allows a version to run outside the sandbox in a channel.</summary>
    public const string RunWithoutSandboxPath = "/api/v1/run-without-sandbox";

    // ---- bodies

    private static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);

    private sealed record Body(JsonObject? Json, IResult? Error);

    private static async Task<Body> ReadBodyAsync(HttpContext context, bool optional = false)
    {
        if (context.Request.ContentLength is > MaxJsonBytes) return new Body(null, Error(413, $"The body is larger than {MaxJsonBytes / (1024 * 1024)} MB."));
        using var reader = new StreamReader(context.Request.Body);
        var text = await reader.ReadToEndAsync(context.RequestAborted);
        if (text.Length > MaxJsonBytes) return new Body(null, Error(413, $"The body is larger than {MaxJsonBytes / (1024 * 1024)} MB."));
        if (string.IsNullOrWhiteSpace(text)) return optional ? new Body(null, null) : new Body(null, Error(400, "The body is a JSON object."));
        try
        {
            return JsonNode.Parse(text) is JsonObject json ? new Body(json, null) : new Body(null, Error(400, "The body is a JSON object."));
        }
        catch (System.Text.Json.JsonException)
        {
            return new Body(null, Error(400, "The body is not JSON."));
        }
    }

    private static string? Text(JsonObject json, string key) => json[key] is JsonValue v && v.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;

    private static string? Text(Microsoft.Extensions.Primitives.StringValues values) => values.Count == 0 || string.IsNullOrWhiteSpace(values[0]) ? null : values[0];

    private static bool Int(JsonObject json, string key, out int? value, out string? problem)
    {
        value = null;
        problem = null;
        if (json[key] is null) return true;
        if (json[key] is JsonValue v && v.TryGetValue<int>(out var number) && number >= 0)
        {
            value = number;
            return true;
        }

        problem = $"{key} is a whole number.";
        return false;
    }
}
