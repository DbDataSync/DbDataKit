using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DbDataKit.Jobs.Api;
using DbDataKit.Runner;
using DbDataKit.Jobs;
using DbDataKit.State;

namespace DbDataKit.Build.Commands.Runner;

/// <summary>
/// The refresh package's preflight (Design: docs/publishing.md#preflight-before-activation): the status of each connection the plans use (`connection status`, read only, with the read logins), turned into findings a control service
/// reads before it serves the version. One step per connection, keyed by it, each with the command's document as its detail. A structure that is not deployed, is behind the project or has a blocked deploy step is an error, because a
/// refresh of this version is refused until the structure is deployed; an object changed outside the tool is a warning; what the command noticed is information.
/// </summary>
public static class BuildPreflight
{
    private static readonly Regex Word = new(@"^[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>The task's input as the manifest declares it, with every connection of <paramref name="connections"/> as its default.</summary>
    public static TaskInput InputOf(IEnumerable<string> connections) =>
        new("connections", DbDataKit.State.ProgressType.Text, Default: string.Join(",", connections), Description: "The connections whose status is read, comma separated (the default: every connection the plans use)");

    /// <summary>The connections named, or the refusal of a name that is not one.</summary>
    public static (IReadOnlyList<string> Connections, string? Refusal) Connections(string text)
    {
        var names = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToList();
        if (names.Count == 0) return ([], "`connections` names no connection.");
        return names.FirstOrDefault(n => !Word.IsMatch(n)) is { } bad ? ([], $"`connections` names `{bad}`, which is not a connection's name.") : (names, null);
    }

    /// <summary>The findings of `connection status <paramref name="connection"/> --format json` that ended with <paramref name="exit"/>.</summary>
    public static IReadOnlyList<PreflightFinding> Findings(string connection, int exit, JsonDocument document)
    {
        var found = new List<PreflightFinding>();
        var root = document.RootElement;
        if (exit is not (CommandExit.Ok or CommandExit.Findings))
        {
            var said = CommandDocument.Describe(document);
            if (said.Length == 0) said = string.Join(" ", CommandDocument.Lines(document, "messages").Concat(CommandDocument.Lines(document, "errors")).TakeLast(5));
            found.Add(new(Preflight.Error, $"`connection status {connection}` ended with exit code {exit}, so where the connection stands is not known. {said}".TrimEnd(), connection));
            return found;
        }

        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("diagnostics", out var diagnostics) && diagnostics.ValueKind == JsonValueKind.Array)
            foreach (var d in diagnostics.EnumerateArray())
            {
                string Text(string name) => d.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
                var severity = Text("severity") switch { "error" => Preflight.Error, "warning" => Preflight.Warning, _ => Preflight.Info };
                found.Add(new(severity, $"{Text("code")}: {Text("title")}{(Text("found") is { Length: > 0 } f ? $" ({f})" : "")}", connection));
            }

        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            if (data.TryGetProperty("objects", out var objects) && objects.ValueKind == JsonValueKind.Array)
                foreach (var o in objects.EnumerateArray())
                {
                    var name = o.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    switch (o.TryGetProperty("state", out var s) ? s.GetString() : null)
                    {
                        case "missing": found.Add(new(Preflight.Error, $"{name} is not on the connection: deploy the project's structure (apply_plan) before this version refreshes it.", connection)); break;
                        case "out_of_band": found.Add(new(Preflight.Warning, $"{name} was changed outside dbdatabuild since it was deployed.", connection)); break;
                    }
                }

            if (data.TryGetProperty("preview", out var preview) && preview.ValueKind == JsonValueKind.Object && preview.TryGetProperty("blocked", out var blocked) && blocked.ValueKind == JsonValueKind.Array)
                foreach (var b in blocked.EnumerateArray()) found.Add(new(Preflight.Error, $"A deploy of the structure is blocked: {b.GetString()}", connection));

            if (data.TryGetProperty("summary", out var summary) && summary.ValueKind == JsonValueKind.Object && summary.TryGetProperty("structure", out var structure) && structure.GetString() == "pending")
            {
                int Count(string name) => summary.TryGetProperty(name, out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : 0;
                found.Add(new(Preflight.Error, $"The deployed structure is behind the project: {Count("steps")} deploy step(s) are pending ({Count("risky")} risky, {Count("destructive")} destructive), and a refresh is refused until they are applied (apply_plan).", connection));
            }

            if (data.TryGetProperty("noticed", out var noticed) && noticed.ValueKind == JsonValueKind.Array)
                foreach (var line in noticed.EnumerateArray()) if (line.GetString() is { Length: > 0 } text) found.Add(new(Preflight.Info, text, connection));
        }

        if (!found.Any(f => f.Severity != Preflight.Info)) found.Insert(0, new(Preflight.Info, "The deployed structure is in step with the project.", connection));
        return found;
    }

    /// <summary>The part of the preflight that compares the bindings of the models that read the table a replication mapping writes.</summary>
    public const string ReplicationsPart = "replications";

    /// <summary>A model of the package that reads the table a replication mapping writes: the model, the reference, the Sync package and its target slots, and the slot of this package the model reads through.</summary>
    public sealed record ReplicationRead(string Model, string Reference, string Package, IReadOnlyList<string> TargetSlots, string Slot);

    /// <summary>The models of the project at <paramref name="project"/> (a package's folder) that refer to a replication mapping, one for each connection the model reads through.</summary>
    public static IReadOnlyList<ReplicationRead> ReplicationReads(string project)
    {
        var validated = DbDataKit.Build.Models.ProjectValidator.Validate(project);
        var defaults = DbDataKit.Build.Models.ProjectConfigLoader.LoadFromProject(project, []).DefaultConnections;
        return [.. validated.DeclaredModels.Where(d => d.Replication is not null).OrderBy(d => d.Name, StringComparer.Ordinal)
            .SelectMany(d => (d.Connections ?? defaults).Select(slot => new ReplicationRead(d.Name, d.Replication!.Reference, d.Replication.Package, d.Replication.TargetSlots, slot)))];
    }

    /// <summary>
    /// The findings of every model of <paramref name="reads"/>: <paramref name="bindingOf"/> answers the connection the run's channel binds a slot of a package to (package, slot), or null, and is asked once for this
    /// package's slot and once for each target slot of the Sync package.
    /// </summary>
    public static async Task<IReadOnlyList<PreflightFinding>> ReplicationFindingsAsync(IReadOnlyList<ReplicationRead> reads, string package, Func<string, string, CancellationToken, Task<string?>> bindingOf, CancellationToken ct)
    {
        var found = new List<PreflightFinding>();
        foreach (var read in reads)
        {
            var own = await bindingOf(package, read.Slot, ct).ConfigureAwait(false);
            var targets = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var slot in read.TargetSlots) targets[slot] = await bindingOf(read.Package, slot, ct).ConfigureAwait(false);
            found.AddRange(ReplicationFindings(read, package, own, targets));
        }
        return found;
    }

    /// <summary>
    /// What the bindings of one model that reads a mapping's table come to: the model reads the table the mapping writes only when the channel binds this package's slot <see cref="ReplicationRead.Slot"/> and one of the Sync
    /// package's target slots to the same connection. Otherwise it is a warning naming both slots, since the model would read a table the mapping does not write. <paramref name="ownBinding"/> is what this package's slot is
    /// bound to, <paramref name="targetBindings"/> what each target slot of the Sync package is bound to (null: not bound).
    /// Design: DbDataBuild/docs/models.md#reading-the-table-a-replication-mapping-writes
    /// </summary>
    public static IReadOnlyList<PreflightFinding> ReplicationFindings(ReplicationRead read, string package, string? ownBinding, IReadOnlyDictionary<string, string?> targetBindings)
    {
        var own = $"`{package}`'s slot `{read.Slot}`";
        if (ownBinding is null) return [new(Preflight.Warning, $"{own} has no binding in this channel, so it is not known whether `{read.Model}` reads the table the mapping `{read.Reference}` writes.", read.Model)];
        var bound = read.TargetSlots.Where(s => targetBindings.GetValueOrDefault(s) is not null).ToList();
        if (bound.Count == 0)
            return [new(Preflight.Warning, $"The Sync package `{read.Package}` binds no connection to {Slots(read.TargetSlots)} in this channel, so `{read.Model}`, which reads the table the mapping `{read.Reference}` writes, reads what `{ownBinding}` holds and the mapping writes nothing there.", read.Model)];
        if (bound.FirstOrDefault(s => string.Equals(targetBindings[s], ownBinding, StringComparison.Ordinal)) is { } same)
            return [new(Preflight.Info, $"`{read.Model}` reads the table the mapping `{read.Reference}` writes: {own} and `{read.Package}`'s slot `{same}` are both bound to `{ownBinding}`.", read.Model)];
        var others = string.Join(", ", bound.Select(s => $"`{read.Package}`'s slot `{s}` to `{targetBindings[s]}`"));
        return [new(Preflight.Warning, $"{own} is bound to `{ownBinding}`, and {others}: `{read.Model}` would read a table the mapping `{read.Reference}` does not write. Bind both slots to the same connection.", read.Model)];

        static string Slots(IReadOnlyList<string> slots) => slots.Count == 1 ? $"its slot `{slots[0]}`" : $"its slots {string.Join(", ", slots.Select(s => $"`{s}`"))}";
    }

    /// <summary>
    /// The findings about the runs of the mappings the package's models read: each mapping the package's record names (<paramref name="recorded"/>) is asked of the Runner as the start a refresh would make
    /// (<paramref name="refusalOf"/>: package, task, inputs), and a start it would refuse is a warning naming the mapping, its package and the Runner's reason (the package is not served in the channel, say). A mapping of a
    /// continuous replication is asked too: nothing fills its table while its package is not served. Nothing is started.
    /// Design: DbDataBuild/DESIGN.md#107-mapping-runs-in-a-refresh
    /// </summary>
    public static async Task<IReadOnlyList<PreflightFinding>> MappingRunFindingsAsync(DbDataKit.Build.Models.RecordedReplications? recorded,
        Func<string, string, IReadOnlyDictionary<string, string>, CancellationToken, Task<string?>> refusalOf, CancellationToken ct)
    {
        var found = new List<PreflightFinding>();
        foreach (var m in (recorded?.Mappings ?? []).DistinctBy(m => m.Reference).OrderBy(m => m.Reference, StringComparer.Ordinal))
        {
            var refusal = await refusalOf(m.Package, m.Replication, DbDataKit.Build.Models.ReplicationStarts.Inputs([m.Mapping]), ct).ConfigureAwait(false);
            found.Add(refusal is null
                ? new(Preflight.Info, $"The mapping `{m.Reference}` of the Sync package `{m.Package}` can be run in this channel{(m.Continuous ? " (its replication is continuous: a refresh reads what has arrived)" : " before the models that read its table")}.", m.Reference)
                : new(Preflight.Warning, $"The mapping `{m.Reference}` of the Sync package `{m.Package}` cannot be run in this channel, so the models that read its table {(m.Continuous ? "read what it holds" : "are skipped")}: {refusal}", m.Reference));
        }
        return found;
    }

    /// <summary>The part of the preflight that asks whether the mappings the package's models read can be run.</summary>
    public const string MappingRunsPart = "mapping runs";

    /// <summary>The step each connection's findings are recorded under, keyed by the part (<c>status &lt;connection&gt;</c>).</summary>
    public static readonly ValueStep<JsonObject, JsonObject> Result = Step.Value<JsonObject, JsonObject>(Preflight.StepName, r => (string?)r["part"] ?? "preflight");
}
