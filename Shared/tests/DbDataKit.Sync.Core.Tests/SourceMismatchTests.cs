using DbDataKit.Sync.Core.Config;

namespace DbDataKit.Sync.Core.Tests;

public sealed class SourceMismatchTests
{
    private static TableMappingConfig Mapping(params ColumnMapping[] columns) => new()
    {
        Name = "orders",
        Sources = [new SourceTableSpec { Table = "orders" }],
        Targets = [new TableSpec { Table = "orders" }],
        ColumnMappings = [.. columns],
    };

    private static ColumnMapping Column(string name, string? value = null, bool isNull = false, string? relationship = null) =>
        new() { SourceColumn = name, TargetColumn = name, Default = value, DefaultNull = isNull, Relationship = relationship };

    [Fact]
    public void A_source_lacks_the_mapped_columns_it_has_not_got_and_a_default_fills_them_instead()
    {
        var mapping = Mapping(Column("id"), Column("amount"), Column("region", "none"), Column("note", isNull: true), Column("name", relationship: "customer"));

        var shape = SourceMismatch.Compare(mapping, ["ID", "name_of_another_table"]);

        Assert.False(shape.Matches);
        Assert.Equal(["amount"], shape.Lacking);
        Assert.Equal("'region' with 'none', 'note' with NULL", shape.Filling);
        Assert.Equal("shop.orders lacks the column 'amount'", shape.Why("shop.orders"));
        Assert.True(SourceMismatch.Compare(mapping, ["id", "amount"]).Matches);
    }

    [Fact]
    public void A_table_without_columns_is_a_table_that_is_not_there()
    {
        var shape = SourceMismatch.Compare(Mapping(Column("region", "none")), []);

        Assert.True(shape.TableMissing);
        Assert.False(shape.Matches);
    }

    [Fact]
    public void Validation_refuses_a_default_on_a_key_or_a_relationship_column_both_kinds_at_once_and_an_unknown_onMismatch()
    {
        Refused(Mapping(Column("id", "1")), m => m.PrimaryKey = ["id"], "part of the key");
        Refused(Mapping(Column("a", "1", isNull: true)), _ => { }, "both a default and defaultNull");
        Refused(Mapping(Column("a", "1", relationship: "customer")), _ => { }, "through the relationship");
        Refused(Mapping(Column("a")), m => m.OnMismatch = "ignore", "it is fail or skip");
        Refused(Mapping(Column("a", "1"), new ColumnMapping { SourceColumn = "a", TargetColumn = "b" }), _ => { }, "different defaults");
        ConfigValidation.ValidateSourceMismatch(Mapping(Column("a", "1"), Column("b", isNull: true)));

        static void Refused(TableMappingConfig mapping, Action<TableMappingConfig> change, string said)
        {
            change(mapping);
            Assert.Contains(said, Assert.Throws<ConfigValidationException>(() => ConfigValidation.ValidateSourceMismatch(mapping)).Message);
        }
    }
}
