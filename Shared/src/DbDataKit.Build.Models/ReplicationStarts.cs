using System.Text.Json;

namespace DbDataKit.Build.Models;

/// <summary>
/// The runs of a replication's task that a Build package may start on its Runner: a pass of the mappings its models read, as its published package records them (<see cref="RecordedReplications"/>), and nothing else. The
/// Runner checks every start a run asks for against the package's own record, so what a package may start is derived from what it reads, with no list written by hand.
/// <para>A start gives the replication's task two inputs: <c>run_all</c> (<c>true</c>: one pass now, whatever the schedule says) and <c>mappings</c> (the text of a JSON array of mapping names).</para>
/// Design: docs/channel-bindings.md#a-run-starts-a-task-of-another-package
/// </summary>
public static class ReplicationStarts
{
    /// <summary>The input of a Sync replication's task that asks for one pass now, whatever the schedule, the holds and the gate say.</summary>
    public const string RunAllInput = "run_all";

    /// <summary>The input of a Sync replication's task that narrows a pass to the named mappings: the text of a JSON array.</summary>
    public const string MappingsInput = "mappings";

    /// <summary>The inputs of a start that runs <paramref name="mappings"/> of a replication once.</summary>
    public static IReadOnlyDictionary<string, string> Inputs(IEnumerable<string> mappings)
    {
        ArgumentNullException.ThrowIfNull(mappings);
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [RunAllInput] = "true",
            [MappingsInput] = JsonSerializer.Serialize(mappings.ToArray()),
        };
    }

    /// <summary>
    /// Why the package whose record is <paramref name="recorded"/> may not start the task <paramref name="task"/> of <paramref name="package"/> with <paramref name="inputs"/>, as the end of a sentence; null when it may.
    /// The task of a replication is named after the replication, so a start is allowed when the record holds a reference to a mapping of that replication of that package, and every mapping the start names is one a model reads.
    /// </summary>
    public static string? Refusal(RecordedReplications? recorded, string package, string task, IReadOnlyDictionary<string, string> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (recorded is null) return $"its published files record no replication mapping its models read ({RecordedReplications.Path}), so it starts no task";
        if (recorded.Problem is { } problem) return problem;
        var referred = recorded.Mappings.Where(m => m.Package == package && m.Replication == task).Select(m => m.Mapping).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (referred.Count == 0) return $"none of its models reads a mapping of the replication '{task}' of the package '{package}' ({RecordedReplications.Path})";
        if (inputs.Keys.FirstOrDefault(k => k is not (RunAllInput or MappingsInput)) is { } other)
            return $"a start of a replication's mappings gives only the inputs '{RunAllInput}' and '{MappingsInput}', not '{other}'";
        if (!inputs.TryGetValue(MappingsInput, out var text)) return $"a start names the mappings it runs (the input '{MappingsInput}'): its models read {Names(referred)}";
        string[]? named;
        try { named = JsonSerializer.Deserialize<string[]>(text); }
        catch (JsonException)
        {
            // recovery: the input is refused in words, the start is not made
            named = null;
        }

        if (named is not { Length: > 0 } || named.Any(string.IsNullOrWhiteSpace)) return $"the input '{MappingsInput}' is the text of a JSON array of mapping names, not '{text}'";
        return named.FirstOrDefault(n => !referred.Contains(n, StringComparer.Ordinal)) is { } unread
            ? $"none of its models reads the mapping '{unread}' of the replication '{task}'; they read {Names(referred)}"
            : null;
    }

    private static string Names(IEnumerable<string> names) => string.Join(", ", names.Select(n => $"'{n}'"));
}
