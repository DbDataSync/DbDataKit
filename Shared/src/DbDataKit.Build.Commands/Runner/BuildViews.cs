using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DbDataKit.Jobs.Api;
using DbDataKit.Runner;
using DbDataKit.Jobs;
using DbDataKit.State;

namespace DbDataKit.Build.Commands.Runner;

/// <summary>
/// The database-facing views of a Build project as read-only manual tasks of its refresh package: the project's tests (`project tests run`), the status of a connection (`connection status`), compare
/// (`connection compare`), what a connection can do (`connection inspect`), its history (`connection monitor`), the data checks of the semantic models (`connection check`, the task `semantic_check`, since `check` is the
/// task that evaluates the models' checks again) and the map of a key (`connection key-map show`). Each runs the command of the same name in the task process with the command's own class (<see cref="Call"/>), as <c>OperationJob</c> does for `apply_plan`, with the read logins the runner's slots fill, and records
/// the command's JSON document as the step <see cref="StepName"/> of the run (without the values, for the views that read them), which the Workspace's Runs tab reads back. Nothing is written to a target. Task names have no hyphen, as the operations' have not, so no refresh plan
/// (`connection-plan`) is taken for one.
/// </summary>
public static class BuildViews
{
    public const string Tests = "tests";
    public const string Status = "status";
    public const string Compare = "compare";
    public const string Inspect = "inspect";
    public const string Monitor = "monitor";
    public const string SemanticCheck = "semantic_check";
    public const string KeyMapShow = "key_map_show";

    /// <summary>How many mappings <see cref="KeyMapShow"/> shows with its values when nobody said.</summary>
    public const int KeyMapLimit = KeyMapCommand.DefaultLimit;

    /// <summary>The most sample rows of each kind of difference <see cref="Compare"/> answers: <c>maxSampleRows</c> of <c>view-limits.json</c>, which the Workspace's Compare tab reads too.</summary>
    public static int MaxSampleRows { get; } = ReadLimit("maxSampleRows");

    private static int ReadLimit(string name)
    {
        using var stream = typeof(BuildViews).Assembly.GetManifestResourceStream("DbDataKit.Build.Commands.Runner.view-limits.json")
            ?? throw new InvalidOperationException("view-limits.json is not embedded in the assembly.");
        using var limits = JsonDocument.Parse(stream);
        return limits.RootElement.GetProperty(name).GetInt32();
    }

    /// <summary>The step a view's document is recorded under.</summary>
    public const string StepName = "view-result";

    /// <summary>The largest document recorded whole; a larger one is recorded as its head (the step's cap is 64 KiB).</summary>
    public const int MaxDocumentBytes = 60 * 1024;

    public static IReadOnlyList<string> All { get; } = [Tests, Status, Compare, Inspect, Monitor, SemanticCheck, KeyMapShow];

    private static readonly Regex Word = new(@"^[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Name = new(@"^[A-Za-z0-9_][A-Za-z0-9_.$/ -]{0,255}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>The inputs of a view as the manifest declares them.</summary>
    public static IReadOnlyList<TaskInput> InputsOf(string task) => task switch
    {
        Tests =>
        [
            new("tests", ProgressType.Text, Default: "", Description: "The tests to run, comma separated (tests/metadata/naming/x.sql is naming.x); blank: every test"),
            new("tags", ProgressType.Text, Default: "", Description: "Run only tests with one of these tags, comma separated"),
            new("kind", ProgressType.Text, Default: "", Description: "metadata, model or blank (both)"),
        ],
        Status =>
        [
            new("connection", ProgressType.Text, Required: true, Description: "The connection whose state is read"),
            new("plan", ProgressType.Text, Default: "", Description: "A refresh plan, to see only that plan's line"),
        ],
        Compare =>
        [
            new("connection", ProgressType.Text, Required: true, Description: "The connection of the table"),
            new("table", ProgressType.Text, Required: true, Description: "The table or view, as schema_name.table_name"),
            new("against", ProgressType.Text, Default: "", Description: "The table to compare it with, as schema_name.table_name"),
            new("against_schema", ProgressType.Text, Default: "", Description: "Compare with the table of the same name under this schema name"),
            new("against_connection", ProgressType.Text, Default: "", Description: "Compare with the table on this connection"),
            new("key", ProgressType.Text, Default: "", Description: "The columns that identify a row, comma separated (blank: the model's grain)"),
            new("columns", ProgressType.Text, Default: "", Description: "Compare only these columns (and the key), comma separated; blank: every column"),
            new("exclude_columns", ProgressType.Text, Default: "", Description: "Leave these columns out of the comparison, comma separated"),
            new("show_values", ProgressType.Bool, Default: "false", Description: "Read values: the smallest and largest of each column and sample rows of each difference. They are answered to the person who asked and not recorded"),
            new("limit", ProgressType.Int, Default: DiffCommand.DefaultLimit.ToString(System.Globalization.CultureInfo.InvariantCulture), Description: $"With show_values, how many sample rows of each kind of difference, up to {MaxSampleRows}"),
        ],
        Inspect =>
        [
            new("connection", ProgressType.Text, Required: true, Description: "The connection: whether each login is set, connects and as whom, what it may do, whether the tracking tables are ready"),
        ],
        Monitor =>
        [
            new("connection", ProgressType.Text, Required: true, Description: "The connection whose history is read"),
            new("plan", ProgressType.Text, Default: "", Description: "A refresh plan: its runs and each member's last success and failure, instead of the tables"),
            new("last", ProgressType.Int, Default: "10", Description: "How many recent rows of each history"),
            new("lane", ProgressType.Text, Default: "", Description: "Only the events of this lane: deploy, refresh or blank (both)"),
            new("event", ProgressType.Text, Default: "", Description: "One event in detail, by its id"),
            new("attention", ProgressType.Bool, Default: "false", Description: "Only what needs attention"),
        ],
        SemanticCheck =>
        [
            new("connection", ProgressType.Text, Required: true, Description: "The connection the semantic models' data checks run against"),
            new("show_values", ProgressType.Bool, Default: "false", Description: "Read the keys or members that break each check (without it only counts are read). They are answered to the person who asked and not recorded"),
            new("limit", ProgressType.Int, Default: "10", Description: "With show_values, how many of each check"),
        ],
        KeyMapShow =>
        [
            new("connection", ProgressType.Text, Required: true, Description: "The connection the map is kept on"),
            new("key", ProgressType.Text, Required: true, Description: "The key kept in a map (declared `method: key_map`)"),
            new("value", ProgressType.Text, Default: "", Description: "Only the mapping with this integer"),
            new("text", ProgressType.Text, Default: "", Description: "Only the mapping with this business key, as stored (the parts joined by U+001F)"),
            new("parts", ProgressType.Text, Default: "", Description: "Only the mapping with this business key, one part per line"),
            new("contains", ProgressType.Text, Default: "", Description: "Only the mappings whose business key contains this text"),
            new("show_values", ProgressType.Bool, Default: "false", Description: "Read the business keys (without it only counts are read). They are answered to the person who asked and not recorded"),
            new("limit", ProgressType.Int, Default: KeyMapLimit.ToString(System.Globalization.CultureInfo.InvariantCulture), Description: "With show_values, how many mappings"),
        ],
        _ => [],
    };

    private static IEnumerable<string> Split(string text) => text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The refusal of inputs no command should be given (an option in the place of a name), or null. Checked by the task before it runs.</summary>
    public static string? Refusal(string task, IReadOnlyDictionary<string, string> inputs)
    {
        string Get(string name) => inputs.TryGetValue(name, out var v) ? v : "";
        switch (task)
        {
            case Tests:
                foreach (var test in Split(Get("tests"))) if (!Name.IsMatch(test)) return $"`tests` names `{test}`, which is not a test.";
                foreach (var tag in Split(Get("tags"))) if (!Word.IsMatch(tag)) return $"`tags` names `{tag}`, which is not a tag.";
                if (Get("kind") is not ("" or "metadata" or "model")) return "`kind` is metadata, model or blank.";
                return null;
            case Status:
                if (!Word.IsMatch(Get("connection"))) return "`connection` is a connection's name.";
                if (Get("plan").Length > 0 && !Word.IsMatch(Get("plan"))) return "`plan` is a refresh plan's name.";
                return null;
            case Compare:
                if (!Word.IsMatch(Get("connection"))) return "`connection` is a connection's name.";
                if (!Name.IsMatch(Get("table"))) return "`table` is schema_name.table_name.";
                if (Get("against").Length > 0 && !Name.IsMatch(Get("against"))) return "`against` is schema_name.table_name.";
                if (Get("against_schema").Length > 0 && !Word.IsMatch(Get("against_schema"))) return "`against_schema` is a schema's name.";
                if (Get("against_connection").Length > 0 && !Word.IsMatch(Get("against_connection"))) return "`against_connection` is a connection's name.";
                foreach (var input in new[] { "key", "columns", "exclude_columns" })
                    foreach (var column in Split(Get(input))) if (!Name.IsMatch(column)) return $"`{input}` names `{column}`, which is not a column.";
                if (Get("limit").Length > 0 && !(int.TryParse(Get("limit"), out var sample) && sample > 0 && sample <= MaxSampleRows)) return $"`limit` is a whole number from 1 to {MaxSampleRows}.";
                return null;
            case Inspect:
                return Word.IsMatch(Get("connection")) ? null : "`connection` is a connection's name.";
            case Monitor:
                if (!Word.IsMatch(Get("connection"))) return "`connection` is a connection's name.";
                if (Get("plan").Length > 0 && !Word.IsMatch(Get("plan"))) return "`plan` is a refresh plan's name.";
                if (Get("last").Length > 0 && !(int.TryParse(Get("last"), out var last) && last > 0)) return "`last` is a whole number above 0.";
                if (Get("lane") is not ("" or "deploy" or "refresh")) return "`lane` is deploy, refresh or blank.";
                if (Get("event").Length > 0 && !Word.IsMatch(Get("event"))) return "`event` is an event's id.";
                return null;
            case SemanticCheck:
                if (!Word.IsMatch(Get("connection"))) return "`connection` is a connection's name.";
                if (Get("limit").Length > 0 && !(int.TryParse(Get("limit"), out var limit) && limit > 0)) return "`limit` is a whole number above 0.";
                return null;
            case KeyMapShow:
                return KeyMapRefusal(inputs) ?? (Get("contains").StartsWith('-') ? "`contains` is text to look for, not an option." : null)
                    ?? (Get("limit").Length > 0 && !(int.TryParse(Get("limit"), out var mappings) && mappings > 0) ? "`limit` is a whole number above 0." : null);
            default:
                return $"`{task}` is not a view ({string.Join(", ", All)}).";
        }
    }

    /// <summary>What a key map's tasks refuse in the inputs they share (the connection, the key, a mapping's integer, text or parts), or null; <see cref="BuildOperations"/>' repair checks the same.</summary>
    internal static string? KeyMapRefusal(IReadOnlyDictionary<string, string> inputs)
    {
        string Get(string name) => inputs.TryGetValue(name, out var v) ? v : "";
        if (!Word.IsMatch(Get("connection"))) return "`connection` is a connection's name.";
        if (!Name.IsMatch(Get("key"))) return "`key` is the name of a key kept in a map.";
        if (Get("value").Length > 0 && !long.TryParse(Get("value"), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out _)) return "`value` is a whole number.";
        if (Get("text").StartsWith('-')) return "`text` is a business key, not an option.";
        foreach (var part in Get("parts").Split('\n')) if (part.StartsWith('-')) return "`parts` holds a business key's parts, not an option.";
        return null;
    }

    /// <summary>A key map's mapping as options: <c>--value</c>, <c>--text</c> and one <c>--part</c> per line of <c>parts</c> (a part keeps its commas).</summary>
    internal static void AddMapping(List<string> args, IReadOnlyDictionary<string, string> inputs)
    {
        string Get(string name) => inputs.TryGetValue(name, out var v) ? v : "";
        if (Get("value").Length > 0) { args.Add("--value"); args.Add(Get("value")); }
        if (Get("text").Length > 0) args.Add("--text=" + Get("text"));
        foreach (var part in Get("parts").Split('\n', StringSplitOptions.RemoveEmptyEntries)) args.Add("--part=" + part.TrimEnd('\r'));
    }

    /// <summary>A key map's mapping as the commands take it: the integer, the stored text and the parts, one per line of <c>parts</c>.</summary>
    internal static (long? Value, string? Text, string[] Parts) Mapping(IReadOnlyDictionary<string, string> inputs)
    {
        string Get(string name) => inputs.TryGetValue(name, out var v) ? v : "";
        long? value = long.TryParse(Get("value"), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;
        return (value, BuildCall.Text(Get("text")), [.. Get("parts").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(p => p.TrimEnd('\r'))]);
    }

    /// <summary>The command line of the view (`project tests run`, `connection status`, `compare`, `inspect`, `monitor`, `check`, `key-map show`), always `--format json`.</summary>
    public static string[] Arguments(string task, IReadOnlyDictionary<string, string> inputs, string project) => [.. Call(task, inputs, project).Arguments];

    /// <summary>The command of a view: its command line and the call that runs it, written together from the inputs. A number left empty is the command's own default.</summary>
    public static BuildCall Call(string task, IReadOnlyDictionary<string, string> inputs, string project)
    {
        string Get(string name) => inputs.TryGetValue(name, out var v) ? v : "";
        var connection = Get("connection");
        var args = new List<string>();
        string command;
        Func<CommandSpec, TextWriter, TextWriter, Func<string, string?>, int> body;
        switch (task)
        {
            case Tests:
            {
                var tests = Split(Get("tests")).ToArray();
                var tags = Split(Get("tags")).ToArray();
                var kind = BuildCall.Text(Get("kind"));
                command = "project tests run";
                args.AddRange(["project", "tests", "run", .. tests]);
                foreach (var tag in tags) { args.Add("--tag"); args.Add(tag); }
                if (kind != null) { args.Add("--kind"); args.Add(kind); }
                body = (spec, o, e, _) => TestCommand.Run(spec, project, tests, tags, kind, TestCommand.DefaultLimit, false, o, e);
                break;
            }
            case Status:
            {
                var plan = BuildCall.Text(Get("plan"));
                command = "connection status";
                args.AddRange(["connection", "status", connection]);
                if (plan != null) args.Add(plan);
                body = (spec, o, e, env) => PlanCommand.Check(spec, project, connection, plan != null ? [plan] : [], o, e, env);
                break;
            }
            case Inspect:
                command = "connection inspect";
                args.AddRange(["connection", "inspect", connection]);
                body = (spec, o, e, env) => InspectCommand.Run(spec, project, connection, o, e, env);
                break;
            case Monitor:
            {
                var plan = BuildCall.Text(Get("plan"));
                var last = BuildCall.Number(Get("last"));
                var lane = BuildCall.Text(Get("lane"));
                var eventId = BuildCall.Text(Get("event"));
                var attention = BuildCall.Flag(Get("attention"));
                command = "connection monitor";
                args.AddRange(["connection", "monitor", connection]);
                if (plan != null) args.Add(plan);
                if (Get("last").Length > 0) { args.Add("--last"); args.Add(Get("last")); }
                if (lane != null) { args.Add("--lane"); args.Add(lane); }
                if (eventId != null) { args.Add("--event"); args.Add(eventId); }
                if (attention) args.Add("--attention");
                body = (spec, o, e, env) => ReportCommand.Run(spec, project, connection, last ?? ReportCommand.DefaultLast, lane, eventId, attention, plan, o, e, env);
                break;
            }
            case SemanticCheck:
            {
                var values = BuildCall.Flag(Get("show_values"));
                var limit = BuildCall.Number(Get("limit"));
                command = "connection check";
                args.AddRange(["connection", "check", connection]);
                if (values) args.Add("--show-values");
                if (Get("limit").Length > 0) { args.Add("--limit"); args.Add(Get("limit")); }
                body = (spec, o, e, env) => CheckCommand.Run(spec, project, connection, values, limit ?? CheckCommand.DefaultLimit, o, e, env);
                break;
            }
            case KeyMapShow:
            {
                var key = Get("key");
                var (value, text, parts) = Mapping(inputs);
                var contains = BuildCall.Text(Get("contains"));
                var values = BuildCall.Flag(Get("show_values"));
                var limit = BuildCall.Number(Get("limit"));
                command = "connection key-map show";
                args.AddRange(["connection", "key-map", "show", connection, key]);
                AddMapping(args, inputs);
                if (contains != null) args.Add("--contains=" + contains);
                if (values) args.Add("--show-values");
                if (Get("limit").Length > 0) { args.Add("--limit"); args.Add(Get("limit")); }
                body = (spec, o, e, env) => KeyMapCommand.Show(spec, project, connection, key, value, text, parts, contains, values, limit ?? KeyMapLimit, o, e, env);
                break;
            }
            default:
            {
                var table = Get("table");
                var against = BuildCall.Text(Get("against"));
                var againstSchema = BuildCall.Text(Get("against_schema"));
                var againstConnection = BuildCall.Text(Get("against_connection"));
                var key = Split(Get("key")).ToArray();
                var values = BuildCall.Flag(Get("show_values"));
                var only = Split(Get("columns")).ToArray();
                var except = Split(Get("exclude_columns")).ToArray();
                var limit = BuildCall.Number(Get("limit"));
                command = "connection compare";
                args.AddRange(["connection", "compare", connection, table]);
                if (against != null) { args.Add("--against"); args.Add(against); }
                if (againstSchema != null) { args.Add("--against-schema"); args.Add(againstSchema); }
                if (againstConnection != null) { args.Add("--against-connection"); args.Add(againstConnection); }
                if (key.Length > 0) { args.Add("--key"); args.AddRange(key); }
                if (only.Length > 0) { args.Add("--columns"); args.AddRange(only); }
                if (except.Length > 0) { args.Add("--exclude-columns"); args.AddRange(except); }
                if (values) args.Add("--show-values");
                if (Get("limit").Length > 0) { args.Add("--limit"); args.Add(Get("limit")); }
                body = (spec, o, e, env) => DiffCommand.Run(spec, project, table, against, againstSchema, againstConnection, connection, key, only, except, values, limit ?? DiffCommand.DefaultLimit, o, e, env);
                break;
            }
        }

        args.AddRange(["--project", project, "--format", "json"]);
        return new BuildCall(command, args, body);
    }

    /// <summary>The document as it is recorded: whole when it fits, else its head with <c>truncated</c> and its size, so a step never fails for the size of what a view said.</summary>
    public static JsonObject Recorded(string task, int exit, JsonDocument document)
    {
        var text = document.RootElement.GetRawText();
        var record = new JsonObject { ["view"] = task, ["exit_code"] = exit };
        if (System.Text.Encoding.UTF8.GetByteCount(text) <= MaxDocumentBytes) record["document"] = JsonNode.Parse(text);
        else
        {
            record["truncated"] = true;
            record["bytes"] = System.Text.Encoding.UTF8.GetByteCount(text);
            record["head"] = text[..Math.Min(text.Length, MaxDocumentBytes / 2)];
        }

        return record;
    }

    /// <summary>
    /// The document of a view that reads values (<see cref="Compare"/>, <see cref="SemanticCheck"/>, <see cref="KeyMapShow"/>) as a run may keep it: the counts, names and types, without the values and without the command's output
    /// lines, which repeat them. A compare loses its sample rows and each column's smallest and largest value, a check the keys or members that break it, a key map its mappings. The values go only into the run's answer.
    /// </summary>
    public static JsonDocument WithoutValues(JsonDocument document)
    {
        var copy = (JsonObject)JsonNode.Parse(document.RootElement.GetRawText())!;
        copy.Remove("messages");
        if (copy["data"] is JsonObject data)
        {
            if (data.ContainsKey("samples")) data["samples"] = null;
            foreach (var stats in (data["column_stats"] as JsonArray)?.OfType<JsonObject>() ?? [])
                foreach (var name in new[] { "left_min", "left_max", "right_min", "right_max" }) stats.Remove(name);
            foreach (var check in (data["checks"] as JsonArray)?.OfType<JsonObject>() ?? [])
                if (check.ContainsKey("examples")) check["examples"] = null;
            if (data.ContainsKey("entries")) data["entries"] = null;
        }

        return JsonDocument.Parse(copy.ToJsonString());
    }

    /// <summary>The step a view's document is recorded under, keyed by the view.</summary>
    public static readonly ValueStep<JsonObject, JsonObject> Result = Step.Value<JsonObject, JsonObject>(StepName, r => (string?)r["view"] ?? "view");
}
