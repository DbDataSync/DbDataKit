using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Lineage;
using DbDataKit.State;
using DbDataKit.Views;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.State;

namespace DbDataGateway.Server.Management;

/// <summary>
/// The compatibility check of a change to what the Gateway serves of a semantic model or an entity model in production: a publish that serves, an activation, a switch, a rollback or a retirement that removes or
/// retypes a member another definition or a saved dashboard, report or query uses is held with a warning (409, code <c>compatibility</c>) until the same call is sent with <c>confirm_compatibility</c>. The
/// confirmation is kept in the Gateway's audit. Nothing is refused for good: the caller's own rights are checked by the call itself.
/// Design: docs/lineage.md#models-a-gateway-serves
/// </summary>
public sealed class GatewayModelMoves(StateDatabase state, UserViewStore userViews, SavedQueryStore savedQueries, string group, IAuditLog audit, TimeProvider? clock = null)
{
    /// <summary>The flag of a held move's body (or query of a DELETE) that lets it go ahead.</summary>
    public const string Confirm = "confirm_compatibility";

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly DefinitionStore _store = new(state);
    private readonly DefinitionPublisher _publisher = new(state, null);

    private sealed record Move(string Kind, string Name, string Words, Func<IReadOnlyDictionary<string, string>?> After);

    /// <summary>The warning that holds the call, or null to let it run: it moves no model, breaks nobody, or is confirmed.</summary>
    public ManagementResult? Hold(string method, string route, System.Collections.Specialized.NameValueCollection query, string? body, ManagementCaller caller)
    {
        if (!caller.Holds(ServerRole.Admin) && !caller.Holds(ServerRole.Publisher)) return null;
        JsonObject json;
        try { json = string.IsNullOrWhiteSpace(body) ? [] : JsonNode.Parse(body) as JsonObject ?? []; }
        catch (JsonException) { return null; } // recovery: the call refuses a body that is not JSON in its own words
        if (MoveOf(method, route, json) is not { } move) return null;

        var name = move.Name.ToLowerInvariant();
        if (_store.Current(move.Kind, name) is not { } served || ModelMembers.Of(move.Kind, served.Content) is not { } before) return null;
        // a version that does not read is left to the call to refuse
        if (move.After() is not { } after) return null;
        var changes = MemberCompatibility.Changes(before, after);
        if (changes.Count == 0) return null;

        var findings = MemberCompatibility.Published(move.Kind, name, changes, Readers());
        var uses = userViews.UsesOf(move.Kind, name).Concat(move.Kind == DefinitionKindNames.SemanticModel ? savedQueries.UsesOf(name) : []).ToList();
        var saved = MemberCompatibility.Saved(move.Kind, name, changes, uses);
        if (findings.Count == 0 && saved.Count == 0) return null;

        // who saved what is an administrator's, as the names of a table's readers are
        var owners = caller.Holds(ServerRole.Admin);
        var warning = MemberCompatibility.Warning($"{move.Words} the {MemberCompatibility.ModelWords(move.Kind)} '{name}'", findings, saved, owners)!;
        if (json[Confirm] is JsonValue c && c.TryGetValue<bool>(out var confirmed) && confirmed || string.Equals(query[Confirm], "true", StringComparison.OrdinalIgnoreCase))
        {
            audit.Append(caller.Audit("compatibility confirm", $"{move.Kind}/{name}",
                $"confirmed: {string.Join(", ", changes.Select(x => $"{x.Change} {x.Member}"))}; {findings.Count} definition reads, {saved.Sum(s => s.Items.Count)} saved uses", _clock.GetUtcNow()));
            return null;
        }
        var message = $"{warning} To go ahead anyway, send the same call again with {Confirm}: true; the Gateway keeps your confirmation in its audit.";
        return new ManagementResult(409, new JsonObject
        {
            ["error"] = message, ["message"] = message, ["code"] = DbDataKit.Runner.RunnerRefusalCodes.Compatibility,
            ["findings"] = CompatibilityJson.Write(findings), ["saved_readers"] = MemberCompatibility.Write(saved, owners),
        });
    }

    private Move? MoveOf(string method, string route, JsonObject json)
    {
        var path = route.StartsWith(GatewayManagement.Prefix + "/", StringComparison.Ordinal) ? route[(GatewayManagement.Prefix.Length + 1)..] : "";
        var parts = path.Split('/');
        switch (parts)
        {
            case ["semantic-models" or "entity-models", var rawName, .. var rest]:
            {
                var kind = parts[0] == "semantic-models" ? DefinitionKindNames.SemanticModel : DefinitionKindNames.EntityModel;
                var name = Uri.UnescapeDataString(rawName);
                return (method, rest) switch
                {
                    ("PUT", []) => new(kind, name, "Publishing this version of", () => Text(json, kind == DefinitionKindNames.SemanticModel ? "catalog" : "model") is { } text ? ModelMembers.OfText(kind, text) : null),
                    ("DELETE", []) => new(kind, name, "Retiring", () => new Dictionary<string, string>()),
                    ("POST", ["rollback"]) when kind == DefinitionKindNames.SemanticModel => new(kind, name, "Rolling back", () => RollbackTarget(kind, name.ToLowerInvariant(), json)),
                    _ => null,
                };
            }
            case ["definitions", DefinitionKindNames.SemanticModel or DefinitionKindNames.EntityModel, var rawName, .. var rest]:
            {
                var kind = parts[1];
                var name = Uri.UnescapeDataString(rawName);
                // another channel than production serves nothing a saved item or a published definition reads
                if (Text(json, "channel") is { } channel && channel != DefinitionStore.Production) return null;
                return (method, rest) switch
                {
                    ("PUT", []) when Text(json, "mode") != "stage" => new(kind, name, "Publishing this version of", () => Text(json, "manifest") is { } manifest ? ModelMembers.Of(kind, manifest) : null),
                    ("POST", ["activate"]) => new(kind, name, "Activating", () => ModelMembers.Of(kind, _publisher.Head(kind, name.ToLowerInvariant())?.Staged is { } staged ? _store.Get(kind, name.ToLowerInvariant(), staged)?.Content : null)),
                    ("POST", ["switch"]) => new(kind, name, "Switching", () => ModelMembers.Of(kind, Number(json, "version") is { } v ? _store.Get(kind, name.ToLowerInvariant(), v)?.Content : null)),
                    ("POST", ["rollback"]) => new(kind, name, "Rolling back", () => ModelMembers.Of(kind, _publisher.Head(kind, name.ToLowerInvariant())?.Previous is { } previous ? _store.Get(kind, name.ToLowerInvariant(), previous)?.Content : null)),
                    ("POST", ["retire"]) => new(kind, name, "Retiring", () => new Dictionary<string, string>()),
                    _ => null,
                };
            }
            default:
                return null;
        }
    }

    // the version a semantic model's rollback serves: the one it names, or the newest before the served one
    private IReadOnlyDictionary<string, string>? RollbackTarget(string kind, string name, JsonObject json)
    {
        var current = _store.Current(kind, name)!.Version;
        var target = Number(json, "to_version") ?? _store.Versions(kind, name).Where(v => v.Version < current).Select(v => v.Version).DefaultIfEmpty(0).Max();
        return ModelMembers.Of(kind, target > 0 ? _store.Get(kind, name, target)?.Content : null);
    }

    // the published definitions of production that read a model of the group, as their own nodes name it
    private IEnumerable<(string Id, PackageNode Node)> Readers()
    {
        foreach (var file in GatewayDefinitionNodes.Files(state).Where(f => f.Channel == DefinitionStore.Production))
        {
            IReadOnlyList<PackageNode> nodes;
            try { (_, nodes) = PackageLineage.ReadDocument(file.Text, $"{PackageLineage.Path} of the {file.Kind} {file.Name}"); }
            catch (LineageGraphException)
            {
                // recovery: the lineage's own answer says which node file does not read; such a version has no node to check
                continue;
            }
            foreach (var node in nodes)
                yield return (LineageIdentity.SuiteObject(LineageIdentity.ImplicitDeployment(group, file.Channel), file.Kind, node.Key.Project, node.Key.Name), node);
        }
    }

    private static string? Text(JsonObject json, string key) => json[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;

    private static int? Number(JsonObject json, string key) => json[key] is JsonValue v && v.TryGetValue<int>(out var n) ? n : null;
}
