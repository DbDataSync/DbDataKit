using System.Text.Json;
using DbDataKit.Dialect;

namespace DbDataKit.Sql.Polyglot;

/// <summary>
/// Classifies SQL statements by parsing them with polyglot-sql: the second opinion of <see cref="ReadOnlyPolicy"/>, which can only refuse more than its lexical check. Each statement's kind comes from the node at its
/// root, and a statement that reads at its root is still a write when any part of it writes:
/// <list type="bullet">
/// <item>a data-modifying common table expression (<c>with x as (delete from t returning *) select * from x</c>), or any other statement nested in it;</item>
/// <item><c>select ... into</c>, which creates a table;</item>
/// <item>a row lock (<c>for update</c>, <c>for share</c>), which blocks writers;</item>
/// <item>advancing or setting a sequence (<c>next value for s</c>, <c>nextval('s')</c>, <c>setval('s', 1)</c>, Oracle's <c>s.nextval</c>).</item>
/// </list>
/// A text the engine cannot parse, and an engine with no polyglot dialect, give null, and a statement whose root node is none of the known kinds is <see cref="SqlStatementKind.Unknown"/>: the policy then refuses
/// the statement. PostgreSQL's <c>table orders</c> is one (polyglot reads it as a column named <c>table</c>); <c>select * from orders</c> says the same.
/// Design: docs/integrations.md#hosted-connections
/// </summary>
public sealed class PolyglotStatementParser : ISqlParser
{
    /// <summary>Statement nodes that only read; a statement of one of these kinds is a read when nothing inside it writes.</summary>
    private static readonly HashSet<string> Reads = new(StringComparer.Ordinal) { "select", "union", "intersect", "except", "values", "subquery", "describe", "show", "summarize", "pivot", "unpivot" };

    /// <summary>Nodes that change the database or the session wherever they appear, with the kind they make a statement.</summary>
    private static readonly Dictionary<string, SqlStatementKind> Writes = new(StringComparer.Ordinal)
    {
        ["insert"] = SqlStatementKind.Insert,
        ["update"] = SqlStatementKind.Update,
        ["delete"] = SqlStatementKind.Delete,
        ["merge"] = SqlStatementKind.Merge,
        ["truncate"] = SqlStatementKind.Ddl,
        ["truncate_table"] = SqlStatementKind.Ddl,
        ["rename_column"] = SqlStatementKind.Ddl,
        ["comment"] = SqlStatementKind.Ddl,
        ["analyze"] = SqlStatementKind.Utility,
        ["grant"] = SqlStatementKind.Dcl,
        ["revoke"] = SqlStatementKind.Dcl,
        ["execute"] = SqlStatementKind.Exec,
        ["call"] = SqlStatementKind.Exec,
        ["command"] = SqlStatementKind.Exec,
        ["copy"] = SqlStatementKind.Utility,
        ["attach"] = SqlStatementKind.Utility,
        ["detach"] = SqlStatementKind.Utility,
        ["install"] = SqlStatementKind.Utility,
        ["export"] = SqlStatementKind.Utility,
        ["load_data"] = SqlStatementKind.Utility,
        ["lock"] = SqlStatementKind.Utility,
        ["locking_statement"] = SqlStatementKind.Utility,
        ["next_value_for"] = SqlStatementKind.Utility,
        ["pragma"] = SqlStatementKind.Utility,
        ["refresh"] = SqlStatementKind.Utility,
        ["set_statement"] = SqlStatementKind.Utility,
        ["transaction"] = SqlStatementKind.Utility,
        ["commit"] = SqlStatementKind.Utility,
        ["rollback"] = SqlStatementKind.Utility,
        ["use"] = SqlStatementKind.Utility,
        ["kill"] = SqlStatementKind.Utility,
        ["cache"] = SqlStatementKind.Utility,
        ["uncache"] = SqlStatementKind.Utility,
    };

    /// <summary>Functions that change a sequence when a query calls them.</summary>
    private static readonly HashSet<string> WritingFunctions = new(StringComparer.OrdinalIgnoreCase) { "nextval", "setval" };

    /// <summary>polyglot's dialect for a suite engine; null for an engine polyglot does not parse.</summary>
    public static string? DialectOf(EngineId engine) => engine.Value switch
    {
        EngineNames.SqlServer => "tsql",
        EngineNames.Fabric => EngineNames.Fabric,
        EngineNames.Postgres => PolyglotDialectNames.PostgreSql,
        EngineNames.MySql or EngineNames.MariaDb => EngineNames.MySql,
        EngineNames.Oracle => EngineNames.Oracle,
        EngineNames.DuckDb => EngineNames.DuckDb,
        _ => null,
    };

    public IReadOnlyList<SqlStatementKind>? Parse(string sql, EngineId engine)
    {
        if (DialectOf(engine) is not { } dialect) return null;
        var parsed = PolyglotSql.Parse(sql ?? "", dialect);
        if (!parsed.Ok || parsed.Data is null) return null;
        using var doc = JsonDocument.Parse(parsed.Data);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
        var kinds = new List<SqlStatementKind>();
        foreach (var statement in doc.RootElement.EnumerateArray())
            kinds.Add(Node(statement) is { } root ? Classify(root.Tag, root.Body) : SqlStatementKind.Unknown);
        return kinds;
    }

    private static SqlStatementKind Classify(string tag, JsonElement body)
    {
        if (Writes.TryGetValue(tag, out var write)) return write;
        if (tag.StartsWith("create_", StringComparison.Ordinal) || tag.StartsWith("drop_", StringComparison.Ordinal) || tag.StartsWith("alter_", StringComparison.Ordinal)) return SqlStatementKind.Ddl;
        if (!Reads.Contains(tag)) return SqlStatementKind.Unknown;
        return FirstWrite(tag, body) ?? SqlStatementKind.Select;
    }

    /// <summary>The kind of the first part of a statement that writes, searching the node and everything under it; null when nothing does.</summary>
    private static SqlStatementKind? FirstWrite(string tag, JsonElement body)
    {
        if (Writes.TryGetValue(tag, out var write)) return write;
        if (tag.StartsWith("create_", StringComparison.Ordinal) || tag.StartsWith("drop_", StringComparison.Ordinal) || tag.StartsWith("alter_", StringComparison.Ordinal)) return SqlStatementKind.Ddl;
        if (body.ValueKind != JsonValueKind.Object) return null;
        if (tag == "select")
        {
            if (body.TryGetProperty("into", out var into) && into.ValueKind != JsonValueKind.Null) return SqlStatementKind.Insert;
            if (body.TryGetProperty("locks", out var locks) && locks.ValueKind == JsonValueKind.Array && locks.GetArrayLength() > 0) return SqlStatementKind.Utility;
        }
        if (tag == "function" && body.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String && WritingFunctions.Contains(name.GetString()!)) return SqlStatementKind.Utility;
        // Oracle advances a sequence through its pseudo-column: order_ids.nextval
        if (tag == "column" && body.TryGetProperty("table", out var owner) && owner.ValueKind == JsonValueKind.Object
            && body.TryGetProperty("name", out var column) && column.ValueKind == JsonValueKind.Object && column.TryGetProperty("name", out var columnName)
            && string.Equals(columnName.GetString(), "nextval", StringComparison.OrdinalIgnoreCase)) return SqlStatementKind.Utility;
        foreach (var field in body.EnumerateObject())
            if (Within(field.Value) is { } found) return found;
        return null;
    }

    private static SqlStatementKind? Within(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                    if (Within(item) is { } found) return found;
                return null;
            case JsonValueKind.Object:
                if (Node(value) is { } node) return FirstWrite(node.Tag, node.Body);
                foreach (var field in value.EnumerateObject())
                    if (Within(field.Value) is { } found) return found;
                return null;
            default:
                return null;
        }
    }

    /// <summary>A node of polyglot's AST: an object with exactly one property, whose value is an object (<c>{"select": {...}}</c>).</summary>
    private static (string Tag, JsonElement Body)? Node(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return null;
        JsonProperty? only = null;
        foreach (var property in value.EnumerateObject())
        {
            if (only is not null) return null;
            only = property;
        }
        return only is { Value.ValueKind: JsonValueKind.Object } p ? (p.Name, p.Value) : null;
    }
}
