using DbDataKit.Sync.Drivers.Abstractions;

namespace DbDataKit.Sync.Engine.Tests;

/// <summary>A source's pass adds the source's name to every row it read, deletes included, under one schema for the rows that share one.</summary>
public sealed class SourceNameRowsTests
{
    private static async IAsyncEnumerable<ChangeRow> Read(params ChangeRow[] rows)
    {
        foreach (var row in rows)
        {
            await Task.Yield();
            yield return row;
        }
    }

    [Fact]
    public async Task Every_row_gets_the_name_in_the_source_column_and_rows_of_one_schema_share_the_new_one()
    {
        var schema = new ChangeSchema(["id", "amount"]);
        var rows = new List<ChangeRow>();
        await foreach (var row in SourceNameRows.With(Read(
                           new ChangeRow(ChangeOperation.Insert, schema, [1, 10m]),
                           new ChangeRow(ChangeOperation.Delete, schema, [2, null])), "store_id", "store_west", CancellationToken.None))
            rows.Add(row);

        Assert.Equal(["id", "amount", "store_id"], rows[0].Schema.ColumnNames);
        Assert.Same(rows[0].Schema, rows[1].Schema);
        Assert.Equal([1, 10m, "store_west"], rows[0].Values);
        Assert.Equal((ChangeOperation.Delete, "store_west"), (rows[1].Operation, rows[1].Values[^1]));
    }
}
