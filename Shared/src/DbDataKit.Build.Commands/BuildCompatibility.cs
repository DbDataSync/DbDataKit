using DbDataKit.Build.Core;
using DbDataKit.Build.Execution;
using DbDataKit.Build.Models;
using DbDataKit.Build.Planning;
using DbDataKit.Lineage;
using DbDataKit.Schema.Planning;

namespace DbDataKit.Build.Commands;

/// <summary>
/// Build's half of the compatibility check: before an apply drops, renames away or retypes a column, the nodes the serving groups serve are asked which read that column, in any channel (<see cref="IGatewayLineage"/>,
/// <see cref="CompatibilityCheck"/>). A semantic model, an app or a page that reads it, or reads a model that does, holds the step with a warning naming the reader and its channel (DDB-444), until the person confirms it with
/// <c>--allow-consumer</c> (its node id, <c>&lt;name&gt;@&lt;channel&gt;</c> or its name); each confirmation used is written in the document of the command. The nodes are given by the host that runs the apply, and a run that is given none
/// asks nothing, and says so. A table is identified as lineage identifies it (<see cref="BuildLineage.IdentityOf"/>), so it is the table the readers' nodes name.
/// Design: docs/lineage.md#the-compatibility-check
/// </summary>
internal static class BuildCompatibility
{
    /// <summary>The columns the plan's steps take away: one per drop, rename or retype step of a table.</summary>
    internal static IReadOnlyList<(PlanStep Step, string Verb, string Column)> Steps(Plan plan) =>
        [.. plan.Steps.Where(s => s.Type == StepType.Ddl).Select(s => (Step: s, Change: ContractSteps.Of(s.Description, s.Reasons))).Where(x => x.Change is not null).Select(x => (x.Step, x.Change!.Value.Verb, x.Change.Value.Column))];

    /// <summary>
    /// Each column the plan takes away, named as the lineage graph names it (<see cref="BuildLineage.IdentityOf"/>, which reads the connection's address): what a dry run on a Runner records, so the control service can ask the
    /// compatibility check before it starts the approved run (<see cref="ApplyPlanContract"/>).
    /// </summary>
    public static IReadOnlyList<ContractedColumn> Changes(Plan plan, ProjectConfig config, Func<string, string?> env)
    {
        var steps = Steps(plan);
        if (steps.Count == 0) return [];
        var connection = BuildLineage.IdentityOf(config, env)(plan.Connection);
        var changes = new List<ContractedColumn>();
        foreach (var (step, verb, column) in steps)
        {
            var (schema, table) = DbDataKit.Build.Targets.Ddl.DdlGenerator.Split(step.Object);
            var dataset = LineageIdentity.Dataset(connection, schema, table);
            var what = verb switch { "drop" => "drop", "rename" => "rename away", _ => "retype" };
            changes.Add(new ContractedColumn($"{what} the column '{column}' of '{step.Object}' (step {step.Id}, connection {plan.Connection})", LineageIdentity.Column(connection, dataset, column), dataset.ToString(),
                verb == "retype" ? ColumnChanges.Retyped : ColumnChanges.Removed));
        }
        return changes;
    }

    /// <summary>The warnings (DDB-444) for the plan's drops and retypes that a reader has not been confirmed for; empty when none is read or each is confirmed. <paramref name="confirmed"/> are the <c>--allow-consumer</c> values.</summary>
    public static async Task<(IReadOnlyList<Diagnostic> Held, IReadOnlyList<string> ConfirmationsUsed, string? Note)> CheckAsync(Plan plan, ProjectConfig config, Func<string, string?> env, IReadOnlyCollection<string> confirmed, Func<string, IGatewayLineage?>? clientFor = null, CancellationToken ct = default)
    {
        var steps = Steps(plan);
        if (steps.Count == 0) return ([], [], null);
        if (clientFor?.Invoke(plan.Connection) is not { } client)
            return ([], [], $"The plan drops or retypes {steps.Count} column(s) and nothing was asked which nodes read them: this run has no serving group's nodes to ask.");
        var changes = Changes(plan, config, env);
        var fetched = await client.FetchAsync(ct).ConfigureAwait(false);
        var findings = CompatibilityCheck.Check([.. changes.Select(c => c.AsChange())], fetched.Definitions.SelectMany(d => d.Nodes));
        var hold = CompatibilityCheck.Hold($"The plan {plan.Id}", findings, fetched.Unreachable, confirmed, "--allow-consumer");
        if (!hold.Held) return ([], hold.ConfirmationsUsed, null);
        return ([new Diagnostic(DiagnosticCatalog.ConsumerReadsColumn, new($"plan:{plan.Id}", 0, 0), hold.Warning!)], [], null);
    }
}
