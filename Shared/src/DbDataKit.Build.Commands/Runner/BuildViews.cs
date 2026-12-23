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
/// task that evaluates the models' checks again) and the map of a key (`connection key-map show`). Each runs the command of the same name through <c>CliApp</c> in the task process, as <c>OperationJob</c> does for `apply_plan`, with the read logins the runner's slots fill, and records
/// the command's JSON document as the step <see cref="StepName"/> of the run, which the Workspace's Runs tab reads back. Nothing is written to a target. Task names have no hyphen, as the operations' have not, so no refresh plan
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
            new("show_values", ProgressType.Bool, Default: "false", Description: "Read values: the smallest and largest of each column and sample rows of each difference"),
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
            new("show_values", ProgressType.Bool, Default: "false", Description: "Read and show the keys or members that break each check (without it only counts are read)"),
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
            new("show_values", ProgressType.Bool, Default: "false", Description: "Read and show the business keys (without it only counts are read)"),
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
                foreach (var column in Split(Get("key"))) if (!Name.IsMatch(column)) return $"`key` names `{column}`, which is not a column.";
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

    /// <summary>The command line of the view (`project tests run`, `connection status`, `compare`, `inspect`, `monitor`, `check`, `key-map show`), always `--format json`.</summary>
    public static string[] Arguments(string task, IReadOnlyDictionary<string, string> inputs, string project)
    {
        string Get(string name) => inputs.TryGetValue(name, out var v) ? v : "";
        var args = new List<string>();
        switch (task)
        {
            case Tests:
                args.AddRange(["project", "tests", "run"]);
                args.AddRange(Split(Get("tests")));
                foreach (var tag in Split(Get("tags"))) { args.Add("--tag"); args.Add(tag); }
                if (Get("kind").Length > 0) { args.Add("--kind"); args.Add(Get("kind")); }
                break;
            case Status:
                args.AddRange(["connection", "status", Get("connection")]);
                if (Get("plan").Length > 0) args.Add(Get("plan"));
                break;
            case Inspect:
                args.AddRange(["connection", "inspect", Get("connection")]);
                break;
            case Monitor:
                args.AddRange(["connection", "monitor", Get("connection")]);
                if (Get("plan").Length > 0) args.Add(Get("plan"));
                if (Get("last").Length > 0) { args.Add("--last"); args.Add(Get("last")); }
                if (Get("lane").Length > 0) { args.Add("--lane"); args.Add(Get("lane")); }
                if (Get("event").Length > 0) { args.Add("--event"); args.Add(Get("event")); }
                if (bool.TryParse(Get("attention"), out var attention) && attention) args.Add("--attention");
                break;
            case SemanticCheck:
                args.AddRange(["connection", "check", Get("connection")]);
                if (bool.TryParse(Get("show_values"), out var checkValues) && checkValues) args.Add("--show-values");
                if (Get("limit").Length > 0) { args.Add("--limit"); args.Add(Get("limit")); }
                break;
            case KeyMapShow:
                args.AddRange(["connection", "key-map", "show", Get("connection"), Get("key")]);
                AddMapping(args, inputs);
                if (Get("contains").Length > 0) args.Add("--contains=" + Get("contains"));
                if (bool.TryParse(Get("show_values"), out var mapValues) && mapValues) args.Add("--show-values");
                if (Get("limit").Length > 0) { args.Add("--limit"); args.Add(Get("limit")); }
                break;
            default:
                args.AddRange(["connection", "compare", Get("connection"), Get("table")]);
                if (Get("against").Length > 0) { args.Add("--against"); args.Add(Get("against")); }
                if (Get("against_schema").Length > 0) { args.Add("--against-schema"); args.Add(Get("against_schema")); }
                if (Get("against_connection").Length > 0) { args.Add("--against-connection"); args.Add(Get("against_connection")); }
                if (Split(Get("key")).ToList() is { Count: > 0 } key) { args.Add("--key"); args.AddRange(key); }
                if (bool.TryParse(Get("show_values"), out var values) && values) args.Add("--show-values");
                break;
        }

        args.AddRange(["--project", project, "--format", "json"]);
        return [.. args];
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

    /// <summary>The step a view's document is recorded under, keyed by the view.</summary>
    public static readonly ValueStep<JsonObject, JsonObject> Result = Step.Value<JsonObject, JsonObject>(StepName, r => (string?)r["view"] ?? "view");
}
