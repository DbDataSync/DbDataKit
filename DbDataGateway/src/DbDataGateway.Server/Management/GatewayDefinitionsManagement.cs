using System.Text.Json.Nodes;
using DbDataKit.State;
using DbDataKit.State.Api;
using DbDataKit.Views;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Serving;

namespace DbDataGateway.Server.Management;

/// <summary>
/// The shared publish API (plan 30 PB02, <see cref="DefinitionsApi"/>) on the Gateway's management listener, for every serving kind of <see cref="ServingKinds"/>, the views' <c>dashboard</c> and <c>report</c> and the actions' <c>action</c>:
/// <c>HEAD</c> and <c>PUT /api/v1/artifacts/{sha256}</c>, <c>GET /api/v1/definitions/{kind}[/{name}]</c>, <c>PUT /api/v1/definitions/{kind}/{name}</c>, <c>POST .../approve|activate|switch|rollback|retire|prune</c>, <c>PUT /api/v1/bindings/{channel}/{kind}/{name}</c>, and the hand-overs (<c>GET</c>, <c>PUT</c> and <c>DELETE /api/v1/settings/handovers[/{client}]</c>, administrators) that give what one client owns to another.
/// The management caller's roles and token decide who the caller is (the client id the token names is what the owner rules compare); every change is in the Gateway's audit. The per-kind endpoints are still there (plan 30: they go when Sync is
/// operational on the Runner) and write the same rows; a definition published here is served by every instance when its follower next looks.
/// </summary>
public sealed class GatewayDefinitionsManagement
{
    public const string Prefix = GatewayManagement.Prefix + "/";

    private readonly DefinitionsApi _api;

    /// <summary>The hooks of the kinds whose publish does more than the registry's checks (plan 30 PB02): the Gateway's semantic models and data sources, with what the per-kind routes check and do.</summary>
    public static IReadOnlyList<IDefinitionKindHook> HooksOf(DbDataKit.Config.Git.LocalConfigCopy copy, GatewaySemanticModels semanticModels, PublishedSemanticModels models, GatewayDataSources dataSources, GatewayEntityModels? entityModels = null)
    {
        var policy = new SignaturePolicy(new GatewaySignatures(copy));
        return [new SemanticModelKindHook(semanticModels, models, policy), new DataSourceKindHook(dataSources, policy), .. entityModels is null ? (IEnumerable<IDefinitionKindHook>)[] : [new EntityModelKindHook(entityModels, policy)]];
    }

    /// <summary>The file of the Gateway's configuration folder that holds the bindings of its definitions' slots in each channel (<c>definition-bindings/1</c>).</summary>
    public const string BindingsFile = "gateway/bindings.yaml";

    /// <summary>Makes the configuration folder's <see cref="BindingsFile"/> the bindings of every publisher over <paramref name="state"/>.</summary>
    public static StateDatabase UseBindings(StateDatabase state, DbDataKit.Config.Git.LocalConfigCopy copy)
    {
        DefinitionBindingStores.Use(state, new DbDataKit.Web.Trust.DefinitionBindingsFile(copy, BindingsFile));
        return state;
    }

    public GatewayDefinitionsManagement(StateDatabase state, DbDataKit.Config.Git.LocalConfigCopy copy, IAuditLog? audit = null, TimeProvider? clock = null, IEnumerable<IDefinitionKindHook>? hooks = null, OwnerHandovers? handovers = null, Func<string, bool>? isClient = null, IPublisherKeys? publishers = null)
    {
        var store = new DefinitionStore(state);
        var payloads = new PayloadStore(state);
        var kinds = ServingKinds.Register(ViewDefinitions.Register(new DefinitionKinds(), ViewPublishingSources.From(store, payloads)));
        DbDataKit.Actions.ActionDefinitions.Register(kinds, name => EntityModelText(store, name));
        var time = clock ?? TimeProvider.System;
        var settings = new GroupSettings(state);
        _api = new DefinitionsApi(new DefinitionPublisher(state, kinds, payloads, ServingKinds.TargetType), store, kinds, payloads, settings, ServingKinds.TargetType,
            (verb, caller, kind, name, channel, outcome, _) => audit?.Append(new AuditEntry(time.GetUtcNow(), "api", "management", caller.ClientId ?? caller.Actor, caller.Actor, false, verb, $"{kind}/{name}" + (channel == "-" ? "" : "/" + channel), outcome, "")),
            verifier: new PolicyKeyVerifier(publishers ?? FixedPublisherKeys.None), policy: new SignaturePolicy(new GatewaySignatures(copy)), publishers: publishers, hooks: hooks, handovers: handovers, isClient: isClient);
    }

    // the newest version of a Store model the group holds, in any channel: a declarative action is checked against what it will change, as a view is checked against a model version
    private static string? EntityModelText(DefinitionStore store, string name)
    {
        var newest = store.Versions(PublishedEntityModels.DefinitionKind, name).OrderByDescending(v => v.Version).FirstOrDefault();
        if (newest is null) return null;
        // the content was checked by the entity model's own validator when it was published
        return System.Text.Json.JsonSerializer.Deserialize<PublishedEntityModels.Content>(newest.Content, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))?.Model;
    }

    public static bool Handles(string route) => route.StartsWith(Prefix, StringComparison.Ordinal) && DefinitionsApi.Handles(route[Prefix.Length..]);

    private static DefinitionsCaller CallerOf(ManagementCaller caller)
    {
        var entry = caller.Audit("", null, "", DateTimeOffset.UtcNow);
        var actor = entry.UserName ?? entry.UserId;
        var client = caller.Token is { IsConsole: false } token ? token.Client.Id : null;
        return new DefinitionsCaller(actor, caller.Holds(ServerRole.Admin), caller.Holds(ServerRole.Publisher), caller.Holds(ServerRole.Viewer), client) { Context = caller };
    }

    public ManagementResult Handle(string method, string route, string? body, ManagementCaller caller) => HandleAsync(method, route, body, caller).GetAwaiter().GetResult();

    /// <summary>The same for a host that awaits: a kind's hook may wait on a data source's test query.</summary>
    public async Task<ManagementResult> HandleAsync(string method, string route, string? body, ManagementCaller caller, CancellationToken ct = default)
    {
        var answer = await _api.HandleAsync(method, route[Prefix.Length..], body, CallerOf(caller), ct);
        return new ManagementResult(answer.Status, answer.Body);
    }

    public bool HasArtifact(string sha256) => _api.HasArtifact(sha256);

    /// <summary>A stored file by hash for a promotion to another group (plan 30 PB06), or null.</summary>
    public Stream? OpenArtifact(string sha256) => _api.OpenArtifact(sha256);

    public async Task<ManagementResult> StoreArtifactAsync(string sha256, Stream body, string? mediaType, ManagementCaller caller, CancellationToken ct)
    {
        var answer = await _api.StoreArtifactAsync(sha256, body, mediaType, CallerOf(caller), ct);
        return new ManagementResult(answer.Status, answer.Body);
    }
}
