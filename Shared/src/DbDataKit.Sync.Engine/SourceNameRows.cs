using System.Runtime.CompilerServices;
using DbDataKit.Sync.Drivers.Abstractions;

namespace DbDataKit.Sync.Engine;

/// <summary>
/// Adds the source's name to every row a source's pass reads, as the mapping's source column: the reader reads the source's own columns, and this is where each row learns
/// which source it came from. A delete carries it too, so the writer finds the row by the whole key.
/// Design: DbDataSync/docs/replication-concepts.md#many-sources-into-one-table
/// </summary>
internal static class SourceNameRows
{
    public static async IAsyncEnumerable<ChangeRow> With(
        IAsyncEnumerable<ChangeRow> rows, string column, string name, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ChangeSchema? read = null;
        ChangeSchema? written = null;
        await foreach (var row in rows.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (!ReferenceEquals(row.Schema, read))
            {
                read = row.Schema;
                written = new ChangeSchema([.. read.ColumnNames, column]);
            }

            var values = new object?[row.Values.Length + 1];
            Array.Copy(row.Values, values, row.Values.Length);
            values[^1] = name;
            yield return row with { Schema = written!, Values = values };
        }
    }
}
