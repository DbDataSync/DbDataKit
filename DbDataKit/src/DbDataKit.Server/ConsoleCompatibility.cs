using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Deploy;
using DbDataKit.Lineage;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>What the console does with a move it relays: send it on with <see cref="Body"/> (the body, with what the check added), or answer <see cref="Answer"/> with <see cref="Status"/> in its place.</summary>
public sealed record RelayGuard(string? Body, int Status = 0, JsonObject? Answer = null);

/// <summary>
/// The compatibility check of a move on a Runner whose group is linked with Gateway groups. The Runner checks a move against the nodes of every channel its group serves; the nodes of the Gateway groups it is linked with (their semantic
/// models, apps, dashboards and reports) are the console's to gather, through the relay, as the person who makes the move. Before the console relays a publish, activation, switch or rollback of a package to such a Runner, it asks the
/// Runner what the move changes (<c>POST .../compatibility</c>: the package's nodes before and after, and the Runner's own findings), reads the nodes each linked Gateway group serves (<c>GET /api/v1/lineage</c>, its
/// <c>definitions</c>), and runs <see cref="CompatibilityCheck"/> with them. A finding, or a Gateway that did not answer, holds the move with a warning (409, code <c>compatibility</c>, the <c>findings</c> of the Runner and the Gateways)
/// until the person sends it again with <c>confirm_compatibility</c>; the console then keeps the confirmation in its audit (<see cref="ConfirmedVerb"/>) and in the note of the move, and the Runner keeps its own. A version published
/// to stage is not refused: it is stored with a hold that names what it breaks, so it waits for an administrator's activation, which is checked again.
/// Design: docs/lineage.md#the-compatibility-check
/// </summary>
public sealed class ConsoleCompatibility(ConsoleGroupLinks links, ConsolePromotions promotions, AuditLog audit)
{
    /// <summary>The console's audit verb of a move that went ahead after the person confirmed its compatibility warning.</summary>
    public const string ConfirmedVerb = "compatibility.confirm";

    /// <summary>The code of a move held by the check, as the Runner answers it.</summary>
    public const string Code = DbDataKit.Runner.RunnerRefusalCodes.Compatibility;

    private static readonly AsyncLocal<bool> Confirmed = new();

    /// <summary>
    /// Marks the moves the console makes for the rest of the current call (a promotion, a deploy and the activation it asks for) as confirmed by the person, who read the compatibility warning and sent the action again confirming it; disposing
    /// the answer ends it.
    /// </summary>
    public static IDisposable Confirming(bool confirmed) => new Scope(confirmed);

    private sealed class Scope : IDisposable
    {
        private readonly bool _before = Confirmed.Value;

        public Scope(bool confirmed) => Confirmed.Value = _before || confirmed;

        public void Dispose() => Confirmed.Value = _before;
    }

    private const string Prefix = "api/v1/definitions/" + DbDataKit.Runner.PackageManifest.DefinitionKind + "/";

    /// <summary>The package and the act of a Runner call that moves a version into a channel (<c>publish</c>, <c>activate</c>, <c>switch</c>, <c>rollback</c>); null for any other call.</summary>
    public static (string Package, string Act)? MoveOf(string method, string path)
    {
        if (!path.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var parts = path[Prefix.Length..].Split('/');
        return (method.ToUpperInvariant(), parts) switch
        {
            ("PUT", [var name]) when name.Length > 0 => (Uri.UnescapeDataString(name), "publish"),
            ("POST", [var name, var act]) when name.Length > 0 && act is "activate" or "switch" or "rollback" => (Uri.UnescapeDataString(name), act),
            _ => null,
        };
    }

    /// <summary>
    /// The body of a Gateway call that changes a model it serves, with <c>confirm_compatibility</c> when the console action making it was confirmed (a deploy or a promotion), so the Gateway lets it run and records the confirmation.
    /// Null for any other call, or when nothing was confirmed.
    /// </summary>
    public static string? ConfirmedGatewayBody(string path, string? body)
    {
        if (!Confirmed.Value || !GatewayModelPaths.Any(p => path.StartsWith(p, StringComparison.Ordinal))) return null;
        try
        {
            if (JsonNode.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body) is not JsonObject json) return null;
            json["confirm_compatibility"] = true;
            return json.ToJsonString();
        }
        catch (JsonException) { return null; } // recovery: a body that is not JSON goes on to the Gateway, which refuses it in its own words
    }

    private static readonly string[] GatewayModelPaths =
        ["api/v1/semantic-models/", "api/v1/entity-models/", "api/v1/definitions/" + DefinitionKindNames.SemanticModel + "/", "api/v1/definitions/" + DefinitionKindNames.EntityModel + "/"];

    /// <summary>The check of the move <paramref name="method"/> <paramref name="path"/> with <paramref name="body"/> on <paramref name="runner"/>, made as <paramref name="person"/>; the body unchanged when the Runner's group is linked with no Gateway group.</summary>
    public async Task<RelayGuard> GuardAsync(RegisteredInstance runner, RelayPerson person, string method, string path, string? body, CancellationToken ct)
    {
        if (MoveOf(method, path) is not var (package, act)) return new(body);
        JsonObject json;
        try { json = string.IsNullOrWhiteSpace(body) ? [] : JsonNode.Parse(body) as JsonObject ?? []; }
        catch (JsonException) { return new(body); } // recovery: a body that is not JSON goes on to the Runner, which refuses it in its own words
        // a console action the person confirmed (a promotion, a deploy) makes its moves confirmed, so the Runner records the confirmation too
        if (Confirmed.Value) json["confirm_compatibility"] = true;
        var gateways = LinkedGateways(runner, person);
        if (gateways.Count == 0) return new(Confirmed.Value ? json.ToJsonString() : body);
        var channel = Text(json, "channel") ?? DefinitionStore.Production;

        var notChecked = new List<string>();
        var runnerFindings = new List<CompatibilityFinding>();
        var gatewayFindings = new List<CompatibilityFinding>();
        var question = new JsonObject { ["act"] = act, ["channel"] = channel, ["version"] = json["version"]?.DeepClone(), ["manifest"] = json["manifest"]?.DeepClone(), ["artifacts"] = json["artifacts"]?.DeepClone() };
        var link = promotions.LinkFor(runner.InstanceId, person);
        var answer = link is null ? null : await AskAsync(link, $"definitions/{DbDataKit.Runner.PackageManifest.DefinitionKind}/{Uri.EscapeDataString(package)}/compatibility", question, ct);
        if (answer is not { Ok: true, Body: { } said })
            notChecked.Add($"{runner.Name} did not say what the move changes ({answer?.Why ?? "it is not registered"}), so the Gateway groups linked with it were not asked who reads it");
        else
        {
            if (said["described"]?.GetValue<bool>() != true) return new(json.ToJsonString());
            runnerFindings.AddRange(CompatibilityJson.Read(said["findings"]));
            var before = LineageJson.ReadDefinitions(new JsonObject { ["definitions"] = said["before"]?.DeepClone() });
            var after = LineageJson.ReadDefinitions(new JsonObject { ["definitions"] = said["after"]?.DeepClone() });
            if (before.Count == 0) return new(json.ToJsonString());
            var (definitions, unreachable) = await GatewayCalls.DefinitionsAsync(gateways, ct);
            gatewayFindings.AddRange(CompatibilityCheck.Check(before, after, definitions.SelectMany(d => d.Nodes)));
            notChecked.AddRange(unreachable.Select(u => $"The Gateway group of {u.Server} did not give the nodes it serves ({u.Why}), so what it serves was not checked"));
        }
        if (gatewayFindings.Count == 0 && notChecked.Count == 0) return new(json.ToJsonString());

        var move = act == "publish" ? $"Publishing this version of '{package}' in '{channel}' on {runner.Name}" : $"The {act} of '{package}' in '{channel}' on {runner.Name}";
        var warning = CompatibilityCheck.Warning(move, [.. runnerFindings, .. gatewayFindings], notChecked)!;
        var serves = act != "publish" || Text(json, "mode") == "serve";
        if (json["confirm_compatibility"] is JsonValue c && c.TryGetValue<bool>(out var confirmed) && confirmed)
        {
            audit.Record(new AuditEvent("user", person.Id, ConfirmedVerb, AuditEvent.Ok, ViaKind: "console", TargetKind: DbDataKit.Runner.PackageManifest.DefinitionKind, TargetId: package,
                Detail: JsonSerializer.Serialize(new { runner = runner.Name, channel, act, findings = gatewayFindings.Select(f => new { f.Reader, f.Table, f.Column, f.Change }).ToArray(), not_checked = notChecked })));
            var key = act == "publish" ? "note" : "reason";
            json[key] = Join(Text(json, key), $"compatibility warning confirmed by {person.Name ?? person.Id}: {warning}");
            return new(json.ToJsonString());
        }
        if (!serves)
        {
            json["hold"] = Join(Text(json, "hold"), warning + " An administrator's activation with confirm_compatibility: true serves it");
            return new(json.ToJsonString());
        }
        var message = $"{warning} To go ahead anyway, send the same call again with confirm_compatibility: true; the console and the Runner keep your confirmation in their audit and in the note of the move.";
        return new(body, 409, new JsonObject
        {
            ["error"] = message, ["message"] = message, ["code"] = Code, ["findings"] = CompatibilityJson.Write([.. runnerFindings, .. gatewayFindings]),
            ["not_checked"] = new JsonArray([.. notChecked.Select(n => (JsonNode)JsonValue.Create(n)!)]),
        });
    }

    /// <summary>The Gateway groups linked with <paramref name="runner"/>'s group, each read through a link as the person (one registered instance of each group).</summary>
    private List<GatewayLineageSource> LinkedGateways(RegisteredInstance runner, RelayPerson person) =>
        [.. links.Read().Links.Where(l => runner.Group is { Length: > 0 } group && l.RunnerGroup == group && l.Gateway is not null).Select(l => l.Gateway!).DistinctBy(g => g.InstanceId)
            .Select(g => new GatewayLineageSource(g.Name, g.Url.ToString().TrimEnd('/'), _ => Task.FromResult(promotions.LinkFor(g.InstanceId, person)
                ?? throw new DeployException($"{g.Name} is not registered any more.", 404))))];

    private sealed record Asked(bool Ok, JsonObject? Body, string? Why);

    private static async Task<Asked> AskAsync(IDefinitionsLink link, string path, JsonObject question, CancellationToken ct)
    {
        using var response = await link.SendAsync(HttpMethod.Post, path, JsonContent.Create(question), ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        JsonObject? body = null;
        try { body = JsonNode.Parse(text) as JsonObject; }
        catch (JsonException) { } // recovery: an answer that is not JSON is said by its status below
        return response.IsSuccessStatusCode && body is not null ? new(true, body, null) : new(false, null, $"it answered {(int)response.StatusCode}{((string?)body?["error"] is { Length: > 0 } e ? " " + e : "")}");
    }

    private static string? Text(JsonObject json, string key) => json[key] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;

    private static string Join(string? first, string second) => first is null ? second : $"{first}; {second}";
}
