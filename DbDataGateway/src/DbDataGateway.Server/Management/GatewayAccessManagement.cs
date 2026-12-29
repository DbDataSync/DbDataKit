using System.Text.Json.Nodes;
using DbDataKit.Operations;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Serving;
using DbDataGateway.Server.State;

namespace DbDataGateway.Server.Management;

/// <summary>
/// The access rules over the management API (plan 22a GP13, GP15). Each call runs one of the operations of <see cref="GatewayAccessOperations"/> as the caller, so the pipeline checks who may, and this
/// holds what they do:
/// <list type="bullet">
/// <item><c>GET /api/v1/access/rules</c>: the definitions that have rules. A viewer gets names and kinds (<c>access rules</c>), so a person can ask about a model; an administrator gets the rules, the state of each rules table, the warnings and the mask key's state (<c>access rules-all</c>).</item>
/// <item><c>GET /api/v1/access/explain?subject=&amp;kind=&amp;model=[&amp;dataset=][&amp;row=column=value...]</c>: why a person or group can or cannot read (<see cref="GatewayAccessInspector"/>). An administrator asks about anyone (<c>access explain-any</c>); any other caller only about themselves (<c>access explain</c>), so nobody learns the rules rows
/// of another person: what the answer lists are the rows of the rules tables that name the person asked about and the groups they are in, never the table.</item>
/// <item><c>GET /api/v1/access/coverage?model=[&amp;dataset=]</c>: the values of the filtered datasets that no rule row covers (<c>access coverage</c>; they are values of the data, so an administrator's).</item>
/// <item><c>GET /api/v1/access/mask-key</c>: whether the group has made its mask key yet (<c>mask-key show</c>). The value is never returned, here or anywhere.</item>
/// <item><c>POST /api/v1/access/mask-key/rotate</c>: replaces the group's key for <c>mask: hash</c> with a new one (<c>mask-key rotate</c>). This deliberately changes every hash mask (a value masked before no longer matches the same value masked after), so the result cache of
/// this instance is cleared with it (the others' entries are keyed by the definition's version and age out with their time-to-live or the next clear); audited.</item>
/// </list>
/// </summary>
public sealed class GatewayAccessManagement(GroupMaskKey key, GatewayCache cache, IAuditLog? audit = null, TimeProvider? time = null, GatewayAccessInspector? inspector = null)
{
    public const string Route = GatewayManagement.Prefix + "/access/mask-key";
    public const string Prefix = GatewayManagement.Prefix + "/access";
    public const string RulesRoute = Prefix + "/rules";
    public const string ExplainRoute = Prefix + "/explain";
    public const string CoverageRoute = Prefix + "/coverage";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public static bool Handles(string route) => route == Route || route.StartsWith(Route + "/", StringComparison.Ordinal) || route is RulesRoute or ExplainRoute or CoverageRoute;

    public async Task<ManagementResult> HandleAsync(string method, string route, ManagementCaller caller, System.Collections.Specialized.NameValueCollection? query = null, CancellationToken cancellationToken = default)
    {
        var operations = new GatewayAccessOperations(this, () => caller);
        // which of the two forms of a question the caller is asked with: the operation itself checks that they may
        var admin = caller.Holds(ServerRole.Admin);
        query ??= [];
        Operation operation;
        JsonObject input = [];
        void Take(params string[] names)
        {
            foreach (var name in names)
                if (!string.IsNullOrWhiteSpace(query[name])) input[name] = query[name];
        }
        switch ((method, route))
        {
            case ("GET", RulesRoute):
                operation = admin ? operations.RulesAll : operations.Rules;
                break;
            case ("GET", ExplainRoute):
                operation = admin ? operations.ExplainAny : operations.Explain;
                Take("model", "subject", "kind", "dataset");
                if (query.GetValues("row") is { Length: > 0 } rows) input["row"] = new JsonArray([.. rows.Select(r => (JsonNode)r)]);
                break;
            case ("GET", CoverageRoute):
                operation = operations.Coverage;
                Take("model", "dataset");
                break;
            case ("GET", Route):
                operation = operations.MaskKeyShow;
                break;
            case ("POST", Route + "/rotate"):
                operation = operations.MaskKeyRotate;
                break;
            case (_, RulesRoute or ExplainRoute or CoverageRoute or Route or Route + "/rotate"):
                return ManagementResult.Problem(405, "This call is not available with that method.");
            default:
                return ManagementResult.Problem(404, "There is no such call.");
        }

        return await GatewayScreenOperation.RunAsync(operation, input, caller, audit, cancellationToken);
    }

    internal bool MaskKeyExists() => key.Exists();

    internal int RotateMaskKey(ManagementCaller caller)
    {
        key.Rotate();
        var cleared = cache.Invalidator.ClearByHand(null, caller.Token?.SubjectName ?? "local");
        audit?.Append(caller.Audit("access mask-key rotate", GroupMaskKey.SecretName, $"the key for hash masks was replaced; {cleared} cache entries cleared", _time.GetUtcNow()));
        return cleared;
    }

    internal JsonObject RulesOf(bool full)
    {
        var rules = Inspector().Rules(full);
        if (full) rules["mask_key"] = new JsonObject { ["exists"] = key.Exists() };
        return rules;
    }

    internal JsonObject ExplainOwn(ManagementCaller caller, GatewayAccessExplainInput input)
    {
        // a person asks about themselves, and only themselves: the console's token names them; the explanation is made for the person it names
        var token = caller.Token;
        if (token is null || input.Kind == "group" || (!string.IsNullOrWhiteSpace(input.Subject) && !GatewayAccessInspector.IsPerson(input.Subject, token.SubjectId, token.SubjectName)))
            throw new OperationFailedException("Only an administrator can explain the access of someone else; ask about yourself.") { Reason = OperationFailures.Forbidden };
        return ExplainOf(caller, token.SubjectId, "person", input.Model, input.Dataset, input.Row, audited: false);
    }

    internal JsonObject ExplainOf(ManagementCaller caller, string subject, string? kind, string model, string? dataset, IReadOnlyList<string>? row, bool audited) => Asked(() =>
    {
        var explanation = Inspector().Explain(subject, string.IsNullOrWhiteSpace(kind) ? null : kind, model, Optional(dataset), GatewayAccessInspector.ParseRow(row ?? []));
        if (audited) Audit(caller, "access explain", $"{subject} on {model}{(Optional(dataset) is null ? "" : "/" + dataset)}");
        return explanation;
    });

    internal JsonObject CoverageOf(ManagementCaller caller, string model, string? dataset) => Asked(() =>
    {
        var coverage = Inspector().Coverage(model, Optional(dataset));
        Audit(caller, "access coverage", $"{model}{(Optional(dataset) is null ? "" : "/" + dataset)}");
        return coverage;
    });

    private static string? Optional(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    private GatewayAccessInspector Inspector() => inspector ?? throw new OperationFailedException("This Gateway serves no access rules.") { Reason = OperationFailures.NotFound };

    // the inspector's answer in words, as the failure an operation gives: its status says whether nothing is there, two things are, or the database did not answer
    private static JsonObject Asked(Func<JsonObject> ask)
    {
        try { return ask(); }
        catch (AccessInspectorException ex)
        {
            throw new OperationFailedException(ex.Message, ex)
            {
                Reason = ex.Status switch { 404 => OperationFailures.NotFound, 409 => OperationFailures.Conflict, 502 => OperationFailures.Upstream, _ => null },
            };
        }
    }

    private void Audit(ManagementCaller caller, string command, string target) => audit?.Append(caller.Audit(command, target, "read", _time.GetUtcNow()));
}
