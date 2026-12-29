using System.Text.Json.Nodes;

namespace DbDataKit.Lineage;

/// <summary>What a dry run of Build's <c>apply_plan</c> read about the columns its plan takes away, as the run records it and the control service reads it back.</summary>
/// <param name="DryRun">Whether the run that recorded it was a dry run.</param>
/// <param name="PlanDigest">The SHA-256 of the plan's text (<c>RunnerProtocol.StatementsDigest</c>): the statements a person approves to apply that plan.</param>
/// <param name="Dropped">Each column a drop, rename or retype step of the plan takes away, with its node and its table's node in the lineage graph.</param>
public sealed record ApplyPlanContractReport(bool DryRun, string PlanDigest, IReadOnlyList<ContractedColumn> Dropped);

/// <summary>
/// The columns Build's <c>apply_plan</c> takes away, read before it runs. The task's dry run records them in its result (<see cref="Property"/> of the step <see cref="ResultStep"/>), with the lineage identities only the Runner
/// can work out (they need the channel's binding of the connection). Before the control service starts the approved run, it reads that dry run, checks that it read the same plan, and asks the Gateways linked with the
/// Runner's group who reads those columns; a published consumer that reads one refuses the run, before it is queued, until the person allows it by name (<see cref="AllowInput"/>).
/// Design: docs/publishing.md#a-build-plan-that-drops-a-column-a-gateway-serves
/// </summary>
public static class ApplyPlanContract
{
    /// <summary>Build's task that applies a plan.</summary>
    public const string Task = "apply_plan";

    /// <summary>The step every Build operation records its command's document under.</summary>
    public const string ResultStep = "operation-result";

    /// <summary>The property of the recorded result that holds <see cref="ApplyPlanContractReport"/>.</summary>
    public const string Property = "contract";

    /// <summary>The task's input that names the consumers the person allows to lose a column they read, comma separated.</summary>
    public const string AllowInput = "allow_consumers";

    /// <summary>The report as JSON: <c>dryRun</c>, <c>planDigest</c> and <c>dropped</c>, each with <c>description</c>, <c>columnId</c> and <c>datasetId</c> as a Store model's contract report has them.</summary>
    public static JsonObject Write(ApplyPlanContractReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return new JsonObject { ["dryRun"] = report.DryRun, ["planDigest"] = report.PlanDigest, ["dropped"] = WriteColumns(report.Dropped) };
    }

    /// <summary>The report <paramref name="node"/> holds, or null when it is not one.</summary>
    public static ApplyPlanContractReport? Read(JsonNode? node)
    {
        if (node is not JsonObject report || (string?)report["planDigest"] is not { Length: > 0 } digest) return null;
        return new ApplyPlanContractReport(report["dryRun"] is JsonValue dry && dry.TryGetValue<bool>(out var isDry) && isDry, digest, ReadColumns(report["dropped"] as JsonArray));
    }

    /// <summary>Columns a contract step takes away, as JSON objects with <c>description</c>, <c>columnId</c> and <c>datasetId</c>.</summary>
    public static JsonArray WriteColumns(IEnumerable<ContractedColumn> columns) =>
        new([.. columns.Select(c => (JsonNode?)new JsonObject { ["description"] = c.Description, ["columnId"] = c.ColumnId, ["datasetId"] = c.DatasetId })]);

    /// <summary>The columns <paramref name="array"/> lists as <see cref="WriteColumns"/> writes them; an entry with no description or column is left out.</summary>
    public static IReadOnlyList<ContractedColumn> ReadColumns(JsonArray? array) =>
        [.. (array ?? []).OfType<JsonObject>().Where(c => (string?)c["description"] is not null && (string?)c["columnId"] is not null)
            .Select(c => new ContractedColumn((string)c["description"]!, (string)c["columnId"]!, (string?)c["datasetId"]))];
}
