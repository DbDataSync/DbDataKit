using System.ComponentModel;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Operations;

namespace DbDataGateway.Server.Management;

/// <summary>The input of <c>access explain</c>: a person's question about themselves.</summary>
public sealed record GatewayAccessExplainInput(
    [property: Description("The semantic model or entity model, as access rules lists it: its name, or semantic-model/<name> or entity-model/<name> when both kinds have it.")] string Model,
    [property: Description("Leave out: you ask about yourself. When given, it is your own account id or name.")] string? Subject = null,
    [property: Description("Leave out, or person.")] string? Kind = null,
    [property: Description("The table (of a semantic model) or entity (of an entity model) to explain; leave out for all of them.")] string? Dataset = null,
    [property: Description("The row asked about, each value as column=value (column=null is NULL); needs dataset.")] IReadOnlyList<string>? Row = null);

/// <summary>The input of <c>access explain-any</c>.</summary>
public sealed record GatewayAccessExplainAnyInput(
    [property: Description("The person (id, name or email) or group whose access to explain.")] string Subject,
    [property: Description("The semantic model or entity model, as access rules-all lists it.")] string Model,
    [property: Description("person or group; leave out to look for a person and then a group of that name.")] string? Kind = null,
    [property: Description("The table or entity to explain; leave out for all of them.")] string? Dataset = null,
    [property: Description("The row asked about, each value as column=value (column=null is NULL); needs dataset.")] IReadOnlyList<string>? Row = null);

/// <summary>The input of <c>access coverage</c>.</summary>
public sealed record GatewayAccessCoverageInput(
    [property: Description("The semantic model or entity model, as access rules-all lists it.")] string Model,
    [property: Description("The table or entity; leave out for all of them.")] string? Dataset = null);

/// <summary>Whether the group has made its mask key; the key itself is never given.</summary>
public sealed record GatewayMaskKey(bool Exists);

/// <summary>The mask key replaced, and how many cached results of this instance were cleared with it.</summary>
public sealed record GatewayMaskKeyRotated(bool Rotated, int Cleared);

/// <summary>
/// The operations of the access rules of this Gateway (<c>access rules|rules-all|explain|explain-any|coverage</c>, <c>mask-key show|rotate</c>), as a person does them on the Access rules screen and an
/// agent does them for them. Each question has a form for the person about themselves and a form, an administrator's, about anyone: the pipeline checks the role, and nothing here compares one. The
/// person's form names no other person and no group, and compares who asks with who is asked about.
/// Design: docs/agent-tools.md#the-gateways-tools
/// </summary>
/// <param name="access">The access rules of this Gateway.</param>
/// <param name="caller">The person of the call being run, as the access rules' audit and questions see them.</param>
public sealed class GatewayAccessOperations(GatewayAccessManagement access, Func<ManagementCaller> caller)
{
    public Operation<GatewayAdminNoInput, JsonObject> Rules => new("access", "rules", "Lists the semantic models and entity models that have access rules: their names and kinds, to ask access explain about", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(access.RulesOf(full: false)))
    { Needs = [Need.OnServer(OperationRoles.Viewer)], DataSchema = AccessSchemas.Rules };

    public Operation<GatewayAdminNoInput, JsonObject> RulesAll => new("access", "rules-all",
        "Shows the access rules of every semantic model and entity model: the row and column rules, the state of each rules table, the warnings and whether the key for hash masks exists", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(access.RulesOf(full: true)))
    { Needs = [Need.OnServer(OperationRoles.Admin)], DataSchema = AccessSchemas.RulesAll };

    public Operation<GatewayAccessExplainInput, JsonObject> Explain => new("access", "explain", "Explains why you can or cannot read a semantic model or entity model: the rules that apply to you and the rows of the rules tables that name you", EffectClass.TargetReadOnly,
        (_, input, _) => Task.FromResult(access.ExplainOwn(caller(), input)))
    { Needs = [Need.OnServer(OperationRoles.Viewer)], DataSchema = AccessSchemas.Explain, TargetInput = ["model"] };

    public Operation<GatewayAccessExplainAnyInput, JsonObject> ExplainAny => new("access", "explain-any", "Explains why a person or group can or cannot read a semantic model or entity model: the rules that apply to them and the rows of the rules tables that name them", EffectClass.TargetReadOnly,
        (_, input, _) => Task.FromResult(access.ExplainOf(caller(), input.Subject, input.Kind, input.Model, input.Dataset, input.Row, audited: true)))
    { Needs = [Need.OnServer(OperationRoles.Admin)], DataSchema = AccessSchemas.Explain, TargetInput = ["subject"], DetailInput = ["model"] };

    public Operation<GatewayAccessCoverageInput, JsonObject> Coverage => new("access", "coverage", "Lists the values of the filtered datasets that no rule row covers, NULL counted, per rule; nobody a rule would include reads those rows", EffectClass.TargetReadOnly,
        (_, input, _) => Task.FromResult(access.CoverageOf(caller(), input.Model, input.Dataset)))
    { Needs = [Need.OnServer(OperationRoles.Admin)], DataSchema = AccessSchemas.Coverage, TargetInput = ["model"] };

    public Operation<GatewayAdminNoInput, GatewayMaskKey> MaskKeyShow => new("mask-key", "show", "Says whether the group has made its key for hash masks; the key itself is never given", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(new GatewayMaskKey(access.MaskKeyExists())))
    { Needs = [Need.OnServer(OperationRoles.Admin)] };

    public Operation<GatewayAdminNoInput, GatewayMaskKeyRotated> MaskKeyRotate => new("mask-key", "rotate",
        "Replaces the group's key for hash masks: every value masked before stops matching the same value masked after, and this instance's cached results are cleared", EffectClass.RepoFilesOnly,
        (_, _, _) => Task.FromResult(new GatewayMaskKeyRotated(true, access.RotateMaskKey(caller()))))
    { Needs = [Need.OnServer(OperationRoles.Admin)], AsksEveryTime = true, Traits = TraitTable.For(EffectClass.RepoFilesOnly) | Traits.Deletes };

    /// <summary>Every operation of the access rules, in the order of the golden list.</summary>
    public IReadOnlyList<Operation> All => [Rules, RulesAll, Explain, ExplainAny, Coverage, MaskKeyShow, MaskKeyRotate];
}
