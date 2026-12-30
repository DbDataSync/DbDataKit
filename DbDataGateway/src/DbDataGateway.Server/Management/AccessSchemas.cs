using DbDataKit.Cli;

namespace DbDataGateway.Server.Management;

/// <summary>
/// The JSON Schemas of what the access rules and the export component answer (<see cref="Serving.GatewayAccessInspector"/>): the data of the <c>access explain</c> and <c>access coverage</c> commands and of the operations of the
/// same names, of <c>access rules</c> and <c>access rules-all</c>, and of <c>views-export show|install</c>. Each object is closed and lists every property; a column's or a value's name is kept as the database spells it.
/// </summary>
internal static class AccessSchemas
{
    private static readonly string Row = DataSchemas.Object([("dataset_column", DataSchemas.String), ("rules_column", DataSchemas.String)], "dataset_column", "rules_column");
    private const string Values = """{ "type": "object", "additionalProperties": { "type": ["string", "null"] } }""";
    private const string Nullable = """{ "type": ["string", "null"] }""";
    private const string NullableBoolean = """{ "type": ["boolean", "null"] }""";
    private const string NullableInteger = """{ "type": ["integer", "null"] }""";

    private static readonly string Table = DataSchemas.Object([("table", DataSchemas.String), ("key", DataSchemas.String), ("state", DataSchemas.String), ("age_seconds", DataSchemas.Integer), ("max_age_seconds", DataSchemas.Integer),
        ("counted_from", DataSchemas.String), ("last_changed", Nullable)], "table", "key", "state", "age_seconds", "max_age_seconds", "counted_from");

    private static readonly string Rule = DataSchemas.Object([("id", DataSchemas.String), ("effect", DataSchemas.String), ("table", DataSchemas.String), ("subject", DataSchemas.String), ("subject_kind", DataSchemas.String),
        ("columns", DataSchemas.ListOf(Row)), ("names", DataSchemas.StringList),
        ("rows", DataSchemas.ListOf(DataSchemas.Object([("subject", DataSchemas.String), ("values", Values)], "subject", "values"))), ("rows_truncated", DataSchemas.Boolean), ("holds", NullableBoolean), ("read_problem", Nullable)],
        "id", "effect", "table", "subject", "subject_kind", "columns", "names", "rows", "rows_truncated");

    private static readonly string Dataset = DataSchemas.Object([("dataset", DataSchemas.String), ("match", DataSchemas.String), ("refusal", Nullable), ("summary", DataSchemas.String),
        ("groups", DataSchemas.ListOf(DataSchemas.Object([("id", DataSchemas.String), ("match", DataSchemas.String), ("included", NullableBoolean), ("rules", DataSchemas.ListOf(Rule))], "id", "match", "rules"))),
        ("verdict", """{ "type": ["object", "null"], "additionalProperties": false, "properties": { "included": { "type": "boolean" }, "decided_by": { "type": "array", "items": { "type": "string" } }, "text": { "type": "string" }, "row": { "type": "object", "additionalProperties": { "type": ["string", "null"] } } } }"""),
        ("missing_columns", DataSchemas.StringList)], "dataset", "match", "summary", "groups", "missing_columns");

    public static readonly string Explain = DataSchemas.Object([("definition", DataSchemas.String), ("subject", DataSchemas.String), ("subject_kind", DataSchemas.String), ("names", DataSchemas.StringList), ("fingerprint", DataSchemas.String),
        ("datasets", DataSchemas.ListOf(Dataset)),
        ("columns", DataSchemas.ListOf(DataSchemas.Object([("dataset", DataSchemas.String), ("column", DataSchemas.String), ("treatment", DataSchemas.String),
            ("rules", DataSchemas.ListOf(DataSchemas.Object([("subject", DataSchemas.String), ("subject_kind", DataSchemas.String), ("treatment", DataSchemas.String), ("mask", Nullable)], "subject", "subject_kind", "treatment")))], "dataset", "column", "treatment", "rules"))),
        ("tables", DataSchemas.ListOf(Table)), ("warnings", DataSchemas.StringList)], "definition", "subject", "subject_kind", "names", "fingerprint", "datasets", "columns", "tables", "warnings");

    public static readonly string Coverage = DataSchemas.Object([("definition", DataSchemas.String),
        ("rules", DataSchemas.ListOf(DataSchemas.Object([("dataset", DataSchemas.String), ("group", DataSchemas.String), ("rule", DataSchemas.String), ("effect", DataSchemas.String), ("table", DataSchemas.String), ("columns", DataSchemas.ListOf(Row)),
            ("uncovered", DataSchemas.Integer), ("values", DataSchemas.ListOf(DataSchemas.Object([("values", Values), ("rows", DataSchemas.Integer)], "values", "rows"))), ("truncated", DataSchemas.Boolean), ("problem", Nullable)],
            "dataset", "group", "rule", "effect", "table", "columns", "uncovered", "values", "truncated")))], "definition", "rules");

    private static readonly (string Name, string Schema)[] Definition =
    [
        ("reference", DataSchemas.String), ("name", DataSchemas.String), ("kind", DataSchemas.String), ("version", NullableInteger), ("has_row_rules", DataSchemas.Boolean), ("has_column_rules", DataSchemas.Boolean),
    ];

    private static readonly string[] DefinitionRequired = ["reference", "name", "kind", "has_row_rules", "has_column_rules"];

    public static readonly string Rules = DataSchemas.Object([("definitions", DataSchemas.ListOf(DataSchemas.Object(Definition, DefinitionRequired)))], "definitions");

    private static readonly string RulesRow = DataSchemas.Object([("id", DataSchemas.String), ("effect", DataSchemas.String), ("table", DataSchemas.String), ("subject", DataSchemas.String), ("subject_kind", DataSchemas.String),
        ("columns", DataSchemas.ListOf(Row)), ("max_age_seconds", NullableInteger)], "id", "effect", "table", "subject", "subject_kind", "columns");

    private static readonly string DatasetRules = DataSchemas.Object([("dataset", DataSchemas.String), ("match", DataSchemas.String),
        ("groups", DataSchemas.ListOf(DataSchemas.Object([("id", DataSchemas.String), ("match", DataSchemas.String), ("rules", DataSchemas.ListOf(RulesRow))], "id", "match", "rules")))], "dataset", "match", "groups");

    private static readonly string ColumnRule = DataSchemas.Object([("subject", DataSchemas.String), ("subject_kind", DataSchemas.String), ("dataset", DataSchemas.String), ("column", DataSchemas.String),
        ("treatment", DataSchemas.String), ("mask", Nullable)], "subject", "subject_kind", "dataset", "column", "treatment");

    public static readonly string RulesAll = DataSchemas.Object([("definitions", DataSchemas.ListOf(DataSchemas.Object([.. Definition,
            ("max_age_seconds", DataSchemas.Integer), ("row", DataSchemas.ListOf(DatasetRules)), ("columns", DataSchemas.ListOf(ColumnRule)), ("tables", DataSchemas.ListOf(Table)),
            ("warnings", """{ "type": ["array", "null"], "items": { "type": "string" } }"""), ("limits_reads_only", DataSchemas.Boolean)], DefinitionRequired))),
        ("mask_key", DataSchemas.Object([("exists", DataSchemas.Boolean)], "exists"))], "definitions", "mask_key");

    public static readonly string ExportState = DataSchemas.Object([("platform", Nullable), ("supported", DataSchemas.Boolean), ("installed", DataSchemas.Boolean), ("whole", DataSchemas.Boolean), ("directory", DataSchemas.String),
        ("release", Nullable), ("chromium", Nullable), ("fonts", Nullable), ("mode", Nullable), ("configured", DataSchemas.Boolean), ("pins_verified", NullableBoolean), ("pins_note", Nullable),
        ("problems", DataSchemas.StringList), ("summary", DataSchemas.String),
        ("install", DataSchemas.Object([("state", DataSchemas.String), ("step", DataSchemas.String), ("bytes", DataSchemas.Integer), ("total", DataSchemas.Integer), ("message", Nullable), ("restart_needed", DataSchemas.Boolean)],
            "state", "step", "bytes", "total", "restart_needed"))],
        "supported", "installed", "whole", "directory", "configured", "problems", "summary", "install");
}
