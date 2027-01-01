using System.Text.RegularExpressions;
using DbDataKit.Build.Models;
using DbDataKit.Semantic.Authoring;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Build.Semantic;

/// <summary>
/// The physical layer of a project's semantic models: its models are the tables, its connections the sources. Nothing is written by hand: a model's columns and logical types are its definition's, its key is
/// its grain, and its physical table on a connection is the model's name (`schema_name.table_name`), which is where the tool builds (or maps) it.
/// </summary>
public sealed partial class ProjectPhysicalLayer : IPhysicalLayer
{
    /// <summary>What a semantic file says for "the project's default connection", so a template does not hard-code an engine.</summary>
    public const string DefaultSource = "default";

    private readonly IReadOnlyDictionary<string, ProjectModel> models;
    private readonly ProjectConfig config;
    private readonly IReadOnlyList<KeyRelationship> keys;

    /// <summary>Layer over the project's models (built and mapped), the relationships their key calls state and its configuration.</summary>
    public ProjectPhysicalLayer(IReadOnlyList<ProjectModel> models, IReadOnlyList<KeyRelationship> keys, ProjectConfig config)
    {
        this.keys = keys;
        this.models = models.GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        this.config = config;
    }

    [GeneratedRegex("^[a-z][a-z0-9_]*$")]
    private static partial Regex SourceName();

    /// <summary>The connection a source of a semantic file stands for: the connection of that name, or for `default` the project's one default connection. Null when it is neither.</summary>
    public string? ConnectionOf(string source)
    {
        if (config.Connections.ContainsKey(source)) return source;
        return source == DefaultSource && config.DefaultConnections.Count == 1 ? config.DefaultConnections[0] : null;
    }

    /// <summary>
    /// The catalog's kind for a connection the tool builds on: `postgres` for a PostgreSQL connection (the catalog is then validated, and its SQL emitted, as PostgreSQL, plan 19 J05), `sqlserver` for the T-SQL
    /// ones (SQL Server and Fabric). The connection's own engine is reported by `project show semantic`.
    /// </summary>
    public string? SourceKind(string source) =>
        ConnectionOf(source) is { } connection && config.Connections[connection].Kind is { IsBuildTarget: true } kind && SourceName().IsMatch(source)
            ? kind.Driver == TargetNames.Postgres ? EngineNames.Postgres : EngineNames.SqlServer
            : null;

    /// <summary>
    /// The joins the project's models state. First the foreign keys (J29): a built model declares them, a mapped model has them from the table it describes. A key whose target is not a model of the project is not a
    /// relationship (the semantic layer can only join models it has); one whose columns the models lack is left to the key's own check, <see cref="ModelForeignKeys"/>. Then the calls of a surrogate key
    /// (<see cref="KeyRelationship"/>), where the owner's <c>grain</c> is the key's column, so the join is many-to-one, and the model declares no foreign key to the owner.
    /// </summary>
    public IReadOnlyList<DeclaredRelationship> DeclaredRelationships
    {
        get
        {
            var declared = models.Values.OrderBy(m => m.Name, StringComparer.Ordinal)
                .SelectMany(m => m.ForeignKeys.Where(f => models.ContainsKey(f.Table)).Select(f => new DeclaredRelationship(f.Name, m.Name, models[f.Table].Name, f.Columns, f.ReferencedColumns, m.DefinitionFile, f.Line)))
                .ToList();
            var pairs = declared.Select(d => (d.FromModel, d.ToModel)).ToHashSet();
            foreach (var call in keys)
            {
                if (!models.TryGetValue(call.Model, out var from) || !models.TryGetValue(call.Owner, out var to) || pairs.Contains((from.Name, to.Name))) continue;
                if (to.Grain is not [var grain] || !string.Equals(grain, call.Key, StringComparison.OrdinalIgnoreCase)) continue;
                // the name carries the model, since every model that calls a key has a column of the same name
                declared.Add(new DeclaredRelationship($"{from.Name.Replace('.', '_')}_{call.Column}", from.Name, to.Name, [call.Column], [call.Key], from.Path, 0) { Key = call.Key });
            }
            return declared;
        }
    }

    /// <inheritdoc />
    public bool KnowsModel(string model) => models.ContainsKey(model);

    /// <inheritdoc />
    public PhysicalTable? Table(string model, string source)
    {
        if (!models.TryGetValue(model, out var found) || ConnectionOf(source) is not { } connection || !found.Connections.Contains(connection, StringComparer.Ordinal)) return null;
        return new PhysicalTable(found.Name, found.Columns.Select(c => new PhysicalColumn(c.Name, CatalogType(c.Type), ScaleOf(c.Type))).ToList(), found.Grain);
    }

    /// <summary>The scale a model's decimal column type declares (<c>DECIMAL(18, 2)</c> is 2, <c>NUMERIC(10)</c> is 0); null for a type that is not a decimal or declares no precision, so the engine's default applies (plan 14a SL09).</summary>
    public static int? ScaleOf(string type)
    {
        var match = DecimalType().Match(type.Trim());
        if (!match.Success) return null;
        return match.Groups[2].Success ? int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
    }

    [GeneratedRegex(@"^(?:DECIMAL|NUMERIC|DEC)\s*\(\s*(\d+)\s*(?:,\s*(\d+)\s*)?\)$", RegexOptions.IgnoreCase)]
    private static partial Regex DecimalType();

    /// <summary>A model's column type as the catalog format names it (`VARCHAR(20)` is `String`, `DECIMAL(18, 2)` is `Decimal`); a type with no equivalent is `Opaque`.</summary>
    public static string CatalogType(string type)
    {
        var t = type.Trim().ToUpperInvariant();
        var name = t.Contains('(') ? t[..t.IndexOf('(')].Trim() : t;
        if (name is "TIMESTAMPTZ" || name.StartsWith("TIMESTAMP WITH TIME ZONE", StringComparison.Ordinal)) return "DateTimeTz";
        return name switch
        {
            "VARCHAR" or "CHAR" or "TEXT" or "STRING" or "NVARCHAR" or "NCHAR" or "BPCHAR" or "UUID" => "String",
            "TINYINT" or "SMALLINT" or "INTEGER" or "INT" or "BIGINT" or "HUGEINT" or "UTINYINT" or "USMALLINT" or "UINTEGER" or "UBIGINT" or "INT2" or "INT4" or "INT8" => "Integer",
            "DECIMAL" or "NUMERIC" => "Decimal",
            "DOUBLE" or "FLOAT" or "REAL" or "FLOAT4" or "FLOAT8" => "Float",
            "BOOLEAN" or "BOOL" => "Boolean",
            "DATE" => "Date",
            "TIME" => "Time",
            "TIMESTAMP" or "DATETIME" => "DateTime",
            _ => "Opaque",
        };
    }
}
