using System.Runtime.CompilerServices;
using DbDataKit.Sync.Drivers.Abstractions;

namespace DbDataKit.Sync.Engine;

/// <summary>
/// Adds the columns a source's table lacks, each with its default, to every row the source's pass reads, before the transforms see it. A row that already carries one of them (the table gained
/// the column after the run started) gets the default as the others do: a run decides what a source lacks once.
/// Design: DbDataSync/docs/replication-concepts.md#a-source-that-does-not-match
/// </summary>
internal static class SourceDefaultRows
{
    public static async IAsyncEnumerable<ChangeRow> With(
        IAsyncEnumerable<ChangeRow> rows, IReadOnlyList<(string Column, object? Value)> defaults, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ChangeSchema? read = null;
        ChangeSchema? written = null;
        var at = new int[defaults.Count];
        var width = 0;
        await foreach (var row in rows.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (!ReferenceEquals(row.Schema, read))
            {
                read = row.Schema;
                var names = read.ColumnNames.ToList();
                for (var i = 0; i < defaults.Count; i++)
                {
                    at[i] = names.FindIndex(n => string.Equals(n, defaults[i].Column, StringComparison.OrdinalIgnoreCase));
                    if (at[i] >= 0) continue;
                    at[i] = names.Count;
                    names.Add(defaults[i].Column);
                }

                written = new ChangeSchema([.. names]);
                width = names.Count;
            }

            var values = new object?[width];
            Array.Copy(row.Values, values, row.Values.Length);
            for (var i = 0; i < defaults.Count; i++)
                values[at[i]] = defaults[i].Value;
            yield return row with { Schema = written!, Values = values };
        }
    }
}
