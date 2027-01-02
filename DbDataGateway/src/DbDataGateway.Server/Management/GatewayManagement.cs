using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Config;
using DbDataKit.Config.Yaml;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Configuration;
using Microsoft.Extensions.Configuration;

namespace DbDataGateway.Server.Management;

/// <summary>What a management call answered: an HTTP status and a JSON body.</summary>
public sealed record ManagementResult(int Status, JsonNode Body)
{
    public static ManagementResult Ok(JsonNode body) => new(200, body);
    public static ManagementResult Problem(int status, string error) => new(status, new JsonObject { ["error"] = error });
}

/// <summary>
/// What the Gateway's management API does (plan 13, P03), apart from how a call arrives: the same answers whether a console asks over https with its token or the command line asks over the local channel. A transport
/// says who is calling and which roles they hold (<paramref name="holds"/>), and this checks the role each call needs.
/// <list type="bullet">
/// <item><c>GET /api/v1/about</c>: which server this is (viewer).</item>
/// <item><c>GET /api/v1/config</c>: every effective setting with where it came from, secrets masked, and what the validator says about the current configuration (admin).</item>
/// <item><c>GET /api/v1/lineage</c>: the Gateway's part of the lineage graph, in the wire form every server's lineage has (viewer; <see cref="GatewayLineage"/>).</item>
/// <item><c>GET /api/v1/state</c> (viewer), <c>GET</c> and <c>POST /api/v1/state/maintenance</c> (viewer, admin): the state and its pending migrations, and the maintenance mode (<c>DbDataKit.State.Api</c>).</item>
/// <item><c>GET</c>, <c>PUT</c> <c>/api/v1/config/server.yaml</c> and <c>POST .../check</c>, <c>.../edit</c>: the serving settings with secrets masked, checked as a draft and written as a commit (admin; <see cref="GatewayServerSettings"/>).</item>
/// <item><c>POST /api/v1/config/validate</c>: body <c>{"files": {"server.yaml": "...", "connections/erp.yaml": "..."}}</c>: whether the configuration would be valid with those files in place of the current ones; nothing is written (admin).</item>
/// </list>
/// A secret is never part of an answer: the settings are shown the way <c>config show</c> shows them, and the sentinel test puts a value in every place a secret can be and looks for it in every answer.
/// </summary>
public sealed partial class GatewayManagement(IConfigurationRoot configuration, string configDirectory, string instanceId, string version, GatewayDataSources? dataSources = null, GatewayIdentities? identities = null, GatewayActivity? activity = null, GatewayCertificate? certificate = null, GatewaySecrets? secrets = null, GatewaySemanticModels? semanticModels = null, DbDataKit.Identity.IdentityAdminApi? identityAdmin = null, GatewayEntityModels? entityModels = null, DbDataKit.State.Api.StateManagement? stateApi = null, GatewayApps? apps = null, GatewayViewsManagement? views = null, IAuditLog? audit = null, GatewayServerSettings? serverSettings = null, GatewayUserQueries? userQueries = null, GatewaySemanticRuns? semanticRuns = null, GatewayLineage? lineage = null, GatewayDefinitionsManagement? definitions = null, GatewayCacheManagement? cache = null, GatewayExportManagement? export = null, GatewayAccessManagement? accessKeys = null, GatewayHostNamesManagement? hostNames = null, GatewayKerberosAccounts? kerberos = null, DbDataKit.Config.Git.LocalConfigCopy? copy = null, Action? reload = null, DbDataKit.Config.Git.GroupConfigCopy? group = null, Func<JsonObject>? identityHome = null, GatewayGroupKeyManagement? groupKey = null, GatewayOutboundManagement? outbound = null, GatewayHostBindingsManagement? hostBindings = null, GatewayConnectionCopies? connectionCopies = null)
{
    /// <summary>The compatibility check of a change to a model the Gateway serves; null checks nothing.</summary>
    public GatewayModelMoves? ModelMoves { get; init; }

    /// <summary>The Gateway's lineage graph as the cache maps a data change to what it serves (24a UC13); null when the lineage is not wired.</summary>
    public DbDataKit.Lineage.LineageGraph? BuildLineage() => lineage?.Build(readers: false, out _);

    public const string Prefix = "/api/v1";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<ManagementResult> HandleAsync(string method, string path, string? body, ManagementCaller caller, CancellationToken cancellationToken = default)
    {
        var route = path.Split('?')[0].TrimEnd('/');
        var query = path.Contains('?') ? System.Web.HttpUtility.ParseQueryString(path[(path.IndexOf('?') + 1)..]) : new System.Collections.Specialized.NameValueCollection();
        method = method.ToUpperInvariant();
        // a change to a model that breaks what reads it waits for the person's confirmation
        if (ModelMoves?.Hold(method, route, query, body, caller) is { } held) return held;
        // the state of this server and its maintenance mode (plan 29b, C05): the shared endpoints, with the same roles and audit as everywhere
        if (stateApi is not null && DbDataKit.State.Api.StateManagement.Handles(route))
        {
            var answer = await stateApi.HandleAsync(method, route, body, caller.ToStateCaller(), cancellationToken);
            return new ManagementResult(answer.Status, answer.Body);
        }
        if (definitions is not null && GatewayDefinitionsManagement.Handles(route))
            return await definitions.HandleAsync(method, route, body, caller, cancellationToken);
        if (lineage is not null && GatewayLineage.Handles(route)) return lineage.Handle(method, caller);
        if (cache is not null && GatewayCacheManagement.Handles(route)) return cache.Handle(method, route, body, caller);
        if (accessKeys is not null && GatewayAccessManagement.Handles(route)) return await accessKeys.HandleAsync(method, route, caller, query, cancellationToken);
        if (groupKey is not null && GatewayGroupKeyManagement.Handles(route)) return groupKey.Handle(method, route, caller);
        if (outbound is not null && GatewayOutboundManagement.Handles(route)) return await outbound.HandleAsync(method, route, body, caller, cancellationToken);
        if (semanticRuns is not null && GatewaySemanticRuns.Handles(route))
            return await semanticRuns.HandleAsync(method, route, path.Contains('?') ? path[(path.IndexOf('?') + 1)..] : null, body, caller, cancellationToken);
        if (userQueries is not null && GatewayUserQueries.Handles(route))
            return await userQueries.HandleAsync(method, route, path.Contains('?') ? path[(path.IndexOf('?') + 1)..] : null, body, caller, cancellationToken);
        if (export is not null && GatewayExportManagement.Handles(route)) return await export.HandleAsync(method, route, body, caller, cancellationToken);
        if (views is not null && GatewayViewsManagement.Handles(route))
            return await views.HandleAsync(method, route, path.Contains('?') ? path[(path.IndexOf('?') + 1)..] : null, body, caller, cancellationToken);
        if (connectionCopies is not null && GatewayConnectionCopies.Handles(route)) return await connectionCopies.HandleAsync(method, route, body, caller, cancellationToken);
        switch ((method, route))
        {
            case ("GET", Prefix + "/about"):
                return caller.Holds(ServerRole.Viewer) ? ManagementResult.Ok(About()) : Denied(ServerRole.Viewer);
            case ("GET", Prefix + "/config"):
                return caller.Holds(ServerRole.Admin) ? ManagementResult.Ok(Config()) : Denied(ServerRole.Admin);
            case ("POST", Prefix + "/config/validate"):
                return caller.Holds(ServerRole.Admin) ? Validate(body) : Denied(ServerRole.Admin);
            case (_, Prefix + "/config/server.yaml" or Prefix + "/config/server.yaml/check" or Prefix + "/config/server.yaml/edit"):
                return serverSettings is null ? ManagementResult.Problem(404, "There is no such call.") : await serverSettings.HandleAsync(method, route, body, caller, cancellationToken);
            case ("GET" or "PUT", Prefix + "/config/copy") when copy is not null:
                return caller.Holds(ServerRole.Admin) ? CopyCall(method, body, caller) : Denied(ServerRole.Admin);
        }

        // where a console sends people to sign in, and reaches the home itself: what the console records when it signs people in through this home
        // Design: Shared/src/DbDataKit.Identity/README.md#how-a-console-signs-people-in
        if (route == DbDataKit.Identity.IdentityAdminApi.Prefix + "/home" && method == "GET")
            return !caller.Holds(ServerRole.Admin) ? Denied(ServerRole.Admin)
                : identityHome is null ? ManagementResult.Problem(404, "This gateway serves no identity home: it serves no https (tls.mode is none).") : ManagementResult.Ok(identityHome());
        if (route == DbDataKit.Identity.IdentityAdminApi.Prefix || route.StartsWith(DbDataKit.Identity.IdentityAdminApi.Prefix + "/", StringComparison.Ordinal))
        {
            // the identity home this gateway serves (13a U21): only when its identity module is on
            if (identityAdmin is null) return ManagementResult.Problem(404, "This gateway serves no identity home: it serves no https (tls.mode is none).");
            JsonNode? json;
            try { json = string.IsNullOrWhiteSpace(body) ? null : JsonNode.Parse(body); }
            catch (JsonException) { return ManagementResult.Problem(400, "The body is not JSON."); }
            if (json is not null and not JsonObject) return ManagementResult.Problem(400, "The body is a JSON object.");
            var rest = path[DbDataKit.Identity.IdentityAdminApi.Prefix.Length..];
            // each call runs one of the home's operations, which checks the role and records the call in the audit
            var pipeline = new DbDataKit.Operations.OperationPipeline(new DbDataKit.Operations.OperationPipelineOptions { Audit = audit is null ? null : new GatewayOperationAudit(audit, caller) });
            var answer = await identityAdmin.HandleAsync(method, rest, json, caller.OperationCaller(), pipeline, cancellationToken);
            return new ManagementResult(answer.Status, answer.Body);
        }
        if (route == Prefix + "/data-sources" || route.StartsWith(Prefix + "/data-sources/", StringComparison.Ordinal))
        {
            if (dataSources is null) return ManagementResult.Problem(404, "There is no such call.");
            // an administrator may do everything; a publishing server client only what the owner rules let it do to its own data sources, which GatewayDataSources checks
            if (!caller.Holds(ServerRole.Admin) && !caller.Holds(ServerRole.Publisher)) return Denied(ServerRole.Admin);
            var rest = route.Length > (Prefix + "/data-sources").Length ? route[(Prefix + "/data-sources/").Length..].Split('/') : [];
            return await dataSources.HandleAsync(method, rest, body, query["expected_version"], caller, cancellationToken);
        }
        if (route == Prefix + "/semantic-models" || route.StartsWith(Prefix + "/semantic-models/", StringComparison.Ordinal))
        {
            if (semanticModels is null) return ManagementResult.Problem(404, "There is no such call.");
            // an administrator may do everything; a publishing server client only what the owner rules let it do to its own models, which GatewaySemanticModels checks
            var rest = route.Length > (Prefix + "/semantic-models").Length ? route[(Prefix + "/semantic-models/").Length..].Split('/') : [];
            // the catalog's content is read by anyone who may query the model (plan 14a SL12, D19); everything else is the administrator's or the publisher's
            if (method == "GET" && rest is [_, "catalog"] && caller.Holds(ServerRole.Viewer)) return semanticModels.Catalog(Uri.UnescapeDataString(rest[0]));
            if (!caller.Holds(ServerRole.Admin) && !caller.Holds(ServerRole.Publisher)) return Denied(ServerRole.Admin);
            return await semanticModels.HandleAsync(method, rest, body, caller, cancellationToken);
        }
        if (route == Prefix + "/entity-models" || route.StartsWith(Prefix + "/entity-models/", StringComparison.Ordinal))
        {
            if (entityModels is null) return ManagementResult.Problem(404, "There is no such call.");
            // a publishing client publishes entity models within the owner rules GatewayEntityModels applies; an administrator does everything (plan 20 O10)
            if (!caller.Holds(ServerRole.Admin) && !caller.Holds(ServerRole.Publisher)) return Denied(ServerRole.Admin);
            var rest = route.Length > (Prefix + "/entity-models").Length ? route[(Prefix + "/entity-models/").Length..].Split('/') : [];
            return await entityModels.HandleAsync(method, rest, body, caller, cancellationToken);
        }
        foreach (var kind in new[] { "apps", "app-instances", "app-approvals", "app-navigation" })
            if (route == Prefix + "/" + kind || route.StartsWith(Prefix + "/" + kind + "/", StringComparison.Ordinal))
            {
                if (apps is null) return ManagementResult.Problem(404, "There is no such call.");
                // a publishing client (a tester's machine, the Workspace) publishes apps and makes their instances; approving is the approver role's, which the publisher role does not give (plan 26, AP26)
                var rest = route.Length > (Prefix + "/" + kind).Length ? route[(Prefix + "/" + kind + "/").Length..].Split('/') : [];
                return await apps.HandleAsync(method, kind, rest, body, caller, cancellationToken);
            }
        if (GatewayKerberosAccounts.Handles(route))
        {
            if (kerberos is null) return ManagementResult.Problem(404, "There is no such call.");
            // the Kerberos accounts: an administrator's, checked and audited by GatewayKerberosAccounts
            return await kerberos.HandleAsync(method, route, body, caller, cancellationToken);
        }
        if (route == Prefix + "/secrets" || route.StartsWith(Prefix + "/secrets/", StringComparison.Ordinal))
        {
            if (secrets is null) return ManagementResult.Problem(404, "There is no such call.");
            // a publishing client keeps the secrets of its own data sources here; an administrator does too, under their own name
            if (!caller.Holds(ServerRole.Admin) && !caller.Holds(ServerRole.Publisher)) return Denied(ServerRole.Admin);
            return await secrets.HandleAsync(method, route[(Prefix.Length + 1)..].Split('/'), body, caller, cancellationToken);
        }
        if (route is Prefix + "/identities" or Prefix + "/auth")
        {
            if (identities is null) return ManagementResult.Problem(404, "There is no such call.");
            if (!caller.Holds(ServerRole.Admin)) return Denied(ServerRole.Admin);
            return await identities.HandleAsync(method, route[(Prefix.Length + 1)..].Split('/'), body, query["expected_version"], caller, cancellationToken);
        }
        var first = route.Length > Prefix.Length ? route[(Prefix.Length + 1)..].Split('/') : [];
        if (first.Length > 0 && first[0] is "overview" or "sessions" or "queries" or "limits" or "throttle" or "notifications")
        {
            if (activity is null) return ManagementResult.Problem(404, "There is no such call.");
            // the feed is what a monitoring view reads, so a viewer may; the rest of what the gateway is doing is for an administrator
            var needed = first[0] is "notifications" or "overview" ? ServerRole.Viewer : ServerRole.Admin;
            if (!caller.Holds(needed)) return Denied(needed);
            return activity.Handle(method, first, query["client"], query["user"], caller, long.TryParse(query["since_id"], out var since) ? since : null);
        }
        if (first is ["host-names"])
        {
            if (hostNames is null) return ManagementResult.Problem(404, "There is no such call.");
            if (!caller.Holds(ServerRole.Admin)) return Denied(ServerRole.Admin);
            return await hostNames.HandleAsync(method, body, caller, cancellationToken);
        }
        if (first is ["host-bindings"])
        {
            if (hostBindings is null) return ManagementResult.Problem(404, "There is no such call.");
            // who reads the bindings may read the instances; binding a name is an administrator's, as putting it on the host-name list is
            if (method == "GET" ? !caller.Holds(ServerRole.Viewer) && !caller.Holds(ServerRole.Publisher) : !caller.Holds(ServerRole.Admin))
                return Denied(method == "GET" ? ServerRole.Viewer : ServerRole.Admin);
            return hostBindings.Handle(method, body, caller);
        }
        if (first.Length > 0 && first[0] is "certificate" or "failures")
        {
            if (certificate is null) return ManagementResult.Problem(404, "There is no such call.");
            if (!caller.Holds(ServerRole.Admin)) return Denied(ServerRole.Admin);
            return certificate.Handle(method, first, body, caller);
        }
        return ManagementResult.Problem(404, "There is no such call.");
    }

    private static ManagementResult Denied(ServerRole needed) => ManagementResult.Problem(403, $"This call needs the {ServerRoles.Name(needed)} role.");

    // ---- the local copy of the console's configuration ----

    /// <summary>
    /// The console's calls on this Gateway's copy of its configuration folder in the central repository: the read, and the folder put in place, checked first as the
    /// Gateway reads its files and then reloaded. A folder taken is recorded in the audit with the commit; a refusal with why.
    /// Design: DbDataKit/README.md#the-servers-configuration
    /// </summary>
    private ManagementResult CopyCall(string method, string? body, ManagementCaller caller)
    {
        var (status, answer) = DbDataKit.Config.Git.ConfigCopyApi.Handle(copy!, method, body, CheckPart, _ => reload?.Invoke(), group);
        if (method == "PUT" && audit is not null)
            audit.Append(caller.Audit(DbDataKit.Config.Git.ConfigCopyApi.ApplyVerb, "config", status == 200 ? $"commit {(string?)answer["held"]?["commit"]}" : $"refused ({status}): {(string?)answer["error"]}", DateTimeOffset.UtcNow));
        return new ManagementResult(status, answer);
    }

    /// <summary>
    /// Why this Gateway cannot run from exactly these files (a configuration folder the console sends: every file of the folder, nothing else), or null when it can. Only the
    /// files of the layout are read, as a start reads them; an error the files cause is named with its file and line.
    /// </summary>
    public string? CheckPart(IReadOnlyDictionary<string, string> files) => LoadPart(files, (load, scratch) =>
    {
        // what the files say wrong, not what the environment of this check lacks
        var errors = load.Diagnostics.Where(d => d.Severity == ConfigSeverity.Error && d.Path.Length > 0)
            .Select(d => $"{d.Path.Replace(scratch, "config")}{(d.Line > 0 ? $":{d.Line}" : "")}: {d.Message}").ToList();
        // the logs: section, whose values the log reads when the folder is read again
        if (load.Value?.Logs is { } logs && LogsProblem(logs) is { } logsProblem) errors.Add(logsProblem);
        // the group's settings files, which the configuration's own load does not read
        if (files.TryGetValue(Tls.HostNames.FileName, out var hostNames) && Tls.HostNames.ParseFile(hostNames, Tls.HostNames.FileName).Problem is { } names) errors.Add(names);
        if (files.TryGetValue(DbDataKit.Apps.HostBindings.FileName, out var hostBindingsFile) && GatewayHostBindingsManagement.CheckFile(hostBindingsFile, files.GetValueOrDefault(Tls.HostNames.FileName)) is { } hostBound) errors.Add(hostBound);
        if (files.ContainsKey(DbDataKit.Connections.Bindings.LifecycleFile.RetiredFileName))
            errors.Add(DbDataKit.Connections.Bindings.LifecycleFile.RetiredFileProblem(DbDataKit.Connections.Bindings.LifecycleFile.RetiredFileName));
        if (files.TryGetValue(GatewayOutbound.FileName, out var outboundList) && GatewayOutbound.Check(outboundList, GatewayOutbound.FileName) is { } listed) errors.Add(listed);
        if (files.TryGetValue(GatewaySignatures.FileName, out var signatures) && GatewaySignatures.Check(signatures, GatewaySignatures.FileName) is { } policy) errors.Add(policy);
        if (files.TryGetValue(DbDataKit.Web.Trust.GatewayLinkConfig.FileName, out var link) && DbDataKit.Web.Trust.GatewayLinkConfig.Check(link, DbDataKit.Web.Trust.GatewayLinkConfig.FileName) is { } linked) errors.Add(linked);
        if (files.TryGetValue(GatewayDefinitionsManagement.BindingsFile, out var bindings) && DbDataKit.Web.Trust.DefinitionBindingsFile.Check(bindings, GatewayDefinitionsManagement.BindingsFile) is { } bound) errors.Add(bound);
        DbDataKit.Dialect.ReleaseChannelList? channels = null;
        try { if (files.TryGetValue(DbDataKit.Connections.Bindings.LifecycleFile.FileName, out var channelsText)) channels = DbDataKit.Connections.Bindings.LifecycleFile.Parse(channelsText, DbDataKit.Connections.Bindings.LifecycleFile.FileName); }
        catch (DbDataKit.Dialect.ReleaseChannelListException ex)
        {
            // recovery: the refusal names the file and the line, and the folder is not taken
            errors.Add(ex.Message);
        }

        foreach (var (path, text) in files.Where(f => f.Key.StartsWith(DbDataKit.Delivery.ServerAlertFolder.Folder, StringComparison.Ordinal)))
            if (DbDataKit.Delivery.ServerAlertFolder.Check(path, text, channels) is { } alerting) errors.Add(alerting);
        return errors.Count == 0 ? null : "The Gateway cannot run from these files: " + string.Join("; ", errors);
    }, refused: message => message);

    private static string? LogsProblem(Configuration.GatewayLogsOptions logs)
    {
        try
        {
            _ = logs.ToSettings(GatewayConfigFile.ServerFileName);
            return null;
        }
        // recovery: a check answers why the section does not read, in words; the log reads the same message when the folder is read again
        catch (DbDataKit.Logs.LogSettingsException ex) { return ex.Message; }
    }

    /// <summary>
    /// The text this instance writes for <paramref name="path"/> of a configuration folder: <c>server.yaml</c> with the group's ports on this instance's own listen
    /// addresses (each instance of a group listens on its own machine), every other file as it is sent.
    /// </summary>
    public string KeepOwnAddresses(string path, string text)
    {
        if (path != GatewayConfigFile.ServerFileName) return text;
        var own = GatewayConfig.Load(configuration).Value;
        var sent = LoadPart(new Dictionary<string, string> { [path] = text }, (load, _) => load.Value, refused: _ => null);
        return own is null || sent is null ? text : Hosting.GatewayListeners.KeepOwnAddresses(text, own, sent, path);
    }

    // the folder's provider watches it (an inotify instance on Linux, 128 per user), so whoever reads a candidate disposes it
    private static ConfigurationRoot ReadScratch(string scratch) =>
        (ConfigurationRoot)new ConfigurationBuilder().Add(new GatewayConfigDirectorySource(scratch)).Build();

    // the files written to a scratch folder and loaded as a start loads them
    private static T LoadPart<T>(IReadOnlyDictionary<string, string> files, Func<GatewayConfigLoad, string, T> read, Func<string, T> refused)
    {
        var scratch = Directory.CreateTempSubdirectory("dbdatagateway-config-folder-").FullName;
        try
        {
            foreach (var (name, text) in files.Where(f => IsLayoutFile(f.Key)))
            {
                var target = Path.Combine(scratch, name.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllText(target, text);
            }
            try
            {
                using var candidate = ReadScratch(scratch);
                return read(GatewayConfig.Load(candidate), scratch);
            }
            catch (InvalidDataException ex) { return refused(ex.Message.Replace(scratch, "config")); }
        }
        finally
        {
            try { Directory.Delete(scratch, recursive: true); } catch (IOException) { }
        }
    }

    private JsonObject About() => new() { ["product"] = "dbdatakit-gateway", ["version"] = version, ["instance_id"] = instanceId, ["api_version"] = ManagementApi.Version };

    private JsonObject Config()
    {
        var load = GatewayConfig.Load(configuration);
        return new JsonObject
        {
            ["valid"] = load.Ok,
            ["schema_version"] = load.Value?.SchemaVersion,
            ["values"] = new JsonArray([.. GatewayConfig.Show(load).Select(e => (JsonNode)new JsonObject
            {
                ["path"] = e.Path, ["value"] = e.Value, ["source"] = e.Source, ["kind"] = e.Kind.ToString().ToLowerInvariant(), ["line"] = e.Line, ["secret"] = e.Secret,
            })]),
            ["diagnostics"] = Diagnostics(load.Diagnostics),
        };
    }

    private sealed record ValidateRequest(Dictionary<string, string>? Files);

    private ManagementResult Validate(string? body)
    {
        var files = ParseFiles(body, out var problem);
        return problem is not null ? ManagementResult.Problem(400, problem) : ValidateFiles(files!);
    }

    private static Dictionary<string, string>? ParseFiles(string? body, out string? problem)
    {
        problem = null;
        try
        {
            var request = string.IsNullOrWhiteSpace(body) ? new ValidateRequest(new()) : JsonSerializer.Deserialize<ValidateRequest>(body, Json);
            return request?.Files ?? new();
        }
        catch (JsonException) { problem = "The body is a JSON object: {\"files\": {\"server.yaml\": \"...\"}}."; return null; }
    }

    /// <summary>Whether the configuration would be valid with these files (layout names, relative to the configuration folder) in place of the current ones. Nothing is written.</summary>
    public ManagementResult ValidateFiles(IReadOnlyDictionary<string, string> files) =>
        WithCandidate(files, load => ManagementResult.Ok(new JsonObject { ["valid"] = load.Ok, ["diagnostics"] = Diagnostics(load.Diagnostics) }));

    /// <summary>The configuration as it would be with these files in place of the current ones, handed to <paramref name="use"/> (the typed settings and the validator's diagnostics); nothing is written to the real folder.</summary>
    public ManagementResult WithCandidate(IReadOnlyDictionary<string, string> files, Func<GatewayConfigLoad, ManagementResult> use)
    {
        // Only the files of the layout, and only inside it: a name that leaves the folder, or is not one of the layout's, is refused before anything is written even to the scratch copy.
        foreach (var name in files.Keys)
            if (!IsLayoutFile(name)) return ManagementResult.Problem(400, $"'{name}' is not a file of the configuration (server.yaml, gateway/auth.yaml, connections/<name>.yaml).");

        var scratch = Directory.CreateTempSubdirectory("dbdatagateway-validate-").FullName;
        try
        {
            if (Directory.Exists(configDirectory)) CopyDirectory(configDirectory, scratch);
            foreach (var (name, text) in files)
            {
                var target = Path.Combine(scratch, name.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllText(target, text);
            }
            try
            {
                using var candidate = ReadScratch(scratch);
                return use(GatewayConfig.Load(candidate));
            }
            catch (InvalidDataException ex)
            {
                // a file that does not parse at all: the reader's own message, which names each file and line
                return ManagementResult.Ok(new JsonObject { ["valid"] = false, ["diagnostics"] = new JsonArray(new JsonObject { ["code"] = "DBP-101", ["severity"] = "error", ["message"] = ex.Message.Replace(scratch, "config") }), ["unreadable"] = true });
            }
        }
        finally
        {
            try { Directory.Delete(scratch, recursive: true); } catch (IOException) { }
        }
    }

    private static bool IsLayoutFile(string name) =>
        name is "server.yaml" or "gateway/auth.yaml"
        || (name.StartsWith("connections/", StringComparison.Ordinal) && name.EndsWith(".yaml", StringComparison.Ordinal) && name["connections/".Length..] is { Length: > 5 } stem && !stem.Contains('/') && !stem.Contains('\\') && !stem.Contains(".."));

    /// <summary>Copies the files of the layout and nothing else: validation reads nothing else in the folder.</summary>
    private static void CopyDirectory(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(from, file);
            if (!IsLayoutFile(relative.Replace(Path.DirectorySeparatorChar, '/'))) continue;
            var target = Path.Combine(to, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    internal static JsonArray DiagnosticsOf(IEnumerable<ConfigDiagnostic> diagnostics) => Diagnostics(diagnostics);

    private static JsonArray Diagnostics(IEnumerable<ConfigDiagnostic> diagnostics) =>
        new([.. diagnostics.Select(d => (JsonNode)new JsonObject
        {
            ["code"] = d.Code, ["severity"] = d.Severity.ToString().ToLowerInvariant(), ["key"] = d.KeyPath, ["file"] = d.Path, ["line"] = d.Line, ["column"] = d.Column, ["message"] = d.Message, ["fix"] = d.Fix,
        })]);
}
