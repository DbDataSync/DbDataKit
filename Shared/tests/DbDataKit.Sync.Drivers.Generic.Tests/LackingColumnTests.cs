using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Sql;
using DbDataKit.Sync.Drivers.Abstractions;

namespace DbDataKit.Sync.Drivers.Generic.Tests;

/// <summary>Planning a target from a source that lacks columns the mapping fills, and reading a default as its column's type.</summary>
public sealed class LackingColumnTests
{
    private static readonly IReadOnlyList<ColumnMetadata> Source = [new("id", "int", false, true, false) { KeyOrdinal = 1 }];

    private static TableMappingConfig Mapping(ColumnMapping filled, params CachedColumn[] cached) => new()
    {
        Name = "orders",
        Sources = [new SourceTableSpec { Table = "orders" }],
        Targets = [new TableSpec { Table = "orders" }],
        ColumnMappings = [new ColumnMapping { SourceColumn = "id", TargetColumn = "id" }, filled],
        SourceColumns = [.. cached],
    };

    [Fact]
    public void A_filled_column_is_declared_from_the_column_cache_or_its_targetType_and_is_nullable_for_NULL()
    {
        var cached = Mapping(new ColumnMapping { SourceColumn = "region", TargetColumn = "region", DefaultNull = true }, new CachedColumn("region", "nvarchar(10)", false, false, false));
        var (fromCache, _) = ProvisioningColumnBuilder.Build(AnsiDialect.Instance, ProvisioningColumnBuilder.WithLacking(Source, cached), cached.ColumnMappings);
        Assert.Equal("region", fromCache[1].Name);
        Assert.True(fromCache[1].IsNullable);

        var typed = Mapping(new ColumnMapping { SourceColumn = "region", TargetColumn = "region", Default = "N", TargetType = "nvarchar(10)" });
        var (fromType, _) = ProvisioningColumnBuilder.Build(AnsiDialect.Instance, ProvisioningColumnBuilder.WithLacking(Source, typed), typed.ColumnMappings);
        Assert.Equal("nvarchar(10)", fromType[1].TypeOverride);
    }

    [Fact]
    public void A_column_that_has_no_default_is_not_added_unless_the_source_is_left_out()
    {
        var mapping = Mapping(new ColumnMapping { SourceColumn = "region", TargetColumn = "region", TargetType = "nvarchar(10)" });
        Assert.Same(Source, ProvisioningColumnBuilder.WithLacking(Source, mapping));

        mapping.OnMismatch = SourceMismatch.Skip;
        Assert.Equal(2, ProvisioningColumnBuilder.WithLacking(Source, mapping).Count);
    }

    [Fact]
    public void A_default_is_read_as_the_target_columns_type()
    {
        var mapping = Mapping(new ColumnMapping { SourceColumn = "n", TargetColumn = "n", Default = "7" });
        mapping.TargetColumns = [new CachedColumn("n", "bigint", true, false, false)];

        Assert.Equal(7L, SourceDefaults.Value(mapping, mapping.ColumnMappings[1], null, AnsiDialect.Instance));
        mapping.ColumnMappings[1].Default = "seven";
        Assert.Throws<FormatException>(() => SourceDefaults.Value(mapping, mapping.ColumnMappings[1], null, AnsiDialect.Instance));
    }
}
