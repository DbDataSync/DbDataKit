using System.Text.RegularExpressions;
using DbDataKit.Runner;
using DbDataKit.Jobs;
using DbDataKit.State;
using DbDataKit.Tracking.Build;

namespace DbDataKit.Build.Commands.Runner;

/// <summary>
/// The person-driven writes of Build as manual-only runner tasks: apply a plan, acknowledge a block, load sample data, load the seeds, create or upgrade the tracking tables (`connection init`), store the project's metadata in the
/// connection (`connection publish`) and repair a key map (`connection key-map repair`) (no write login on a server: every person-driven write is a manual runner task). What each task runs is the command
/// of the same name through <c>CliApp</c> in the task process (the seed load, which has no command, calls the library instead), so the statements, the gate, the tracking rows and the refusals are exactly what the command line gives; what is new is who the run is for (the person the
/// Build server signed in, <see cref="Actor.Variable"/> from the run's record) and where the login comes from (the runner's binding of the slot, never a server's store). Task names have no hyphen, which every refresh task's name has
/// (`connection-plan`), so a plan can never be mistaken for one of these.
/// </summary>
public static class BuildOperations
{
    public const string ApplyPlan = "apply_plan";
    public const string Ack = "ack";
    public const string SampleData = "sample_data";
    public const string Seeds = "seeds";
    public const string Init = "init";
    public const string Publish = "publish";
    public const string KeyMapRepair = "key_map_repair";

    public static IReadOnlyList<string> All { get; } = [ApplyPlan, Ack, SampleData, Seeds, Init, Publish, KeyMapRepair];

    /// <summary>The step a command's document is recorded under, so the run's result holds what the command printed (every operation but <see cref="Seeds"/>, which runs no command).</summary>
    public const string StepName = "operation-result";

    /// <summary>Whether the task runs a command, and so records its document as <see cref="StepName"/>.</summary>
    public static bool RecordsDocument(string task) => task != Seeds;

    /// <summary>The step a command's document is recorded under, keyed by the task.</summary>
    public static readonly DbDataKit.Jobs.Api.ValueStep<System.Text.Json.Nodes.JsonObject, System.Text.Json.Nodes.JsonObject> Result =
        DbDataKit.Jobs.Step.Value<System.Text.Json.Nodes.JsonObject, System.Text.Json.Nodes.JsonObject>(StepName, r => (string?)r["operation"] ?? "operation");

    /// <summary>The document as it is recorded: whole when it fits, else its head, as a view's is (<see cref="BuildViews.Recorded"/>), under the operation's name.</summary>
    public static System.Text.Json.Nodes.JsonObject Recorded(string task, int exit, System.Text.Json.JsonDocument document)
    {
        var record = BuildViews.Recorded(task, exit, document);
        record.Remove("view");
        var named = new System.Text.Json.Nodes.JsonObject { ["operation"] = task };
        foreach (var (key, value) in record.ToList()) { record.Remove(key); named[key] = value; }
        return named;
    }

    /// <summary>The package of a project's operations on a runner: its refresh package's name with `-ops` (the project folder's name, as `project publish --operations` names it when `--package` is not given).</summary>
    public static string PackageOf(string projectId) => Cap(RunnerProject.NameOf(projectId), 64 - 4) + "-ops";

    private static string Cap(string text, int length) => text.Length > length ? text[..length] : text;

    /// <summary>The operation as the route and the console name it (`apply-plan`) to the task's name (`apply_plan`); null when it is none of them.</summary>
    public static string? TaskOf(string operation) => operation.Replace('-', '_') is var name && All.Contains(name) ? name : null;

    private static readonly Regex Word = new(@"^[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ObjectName = new(@"^[A-Za-z0-9_][A-Za-z0-9_.$ -]{0,255}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>The inputs of a task as the manifest declares them (the names a run is started with).</summary>
    public static IReadOnlyList<TaskInput> InputsOf(string task) => task switch
    {
        ApplyPlan =>
        [
            new("connection", ProgressType.Text, Required: true, Description: "The connection the plan is for"),
            new("plan", ProgressType.Text, Required: true, Description: "The plan's id (`2026-11-12-0a1b2c3d`): kept in the tracking tables (`plans.deploy.keep: database`), or the id of the text in plan_text"),
            new("plan_text", ProgressType.Text, Default: "", Description: "The text of a plan that lives in a file, when it is not kept in the tracking tables"),
            new("allow_risky", ProgressType.Bool, Default: "false", Description: "Allow the plan's risky steps"),
            new("allow_destructive", ProgressType.Text, Default: "", Description: "Objects (comma separated) whose destructive steps are allowed"),
            new("allow_consumers", ProgressType.Text, Default: "", Description: "Published consumers (comma separated) that may lose a column they read"),
            new("input_pins", ProgressType.Text, Default: "", Description: "`[model.load.]name=value`, one per line: the values of inputs that moved since the plan"),
        ],
        Ack =>
        [
            new("connection", ProgressType.Text, Required: true, Description: "The connection the decision is recorded for"),
            new("kind", ProgressType.Text, Required: true, Description: "drift, definition or history"),
            new("name", ProgressType.Text, Required: true, Description: "The object (drift), the model (definition) or `model.column` (history)"),
            new("reason", ProgressType.Text, Required: true, Description: "Why the change is accepted; recorded with the person"),
        ],
        SampleData =>
        [
            new("connection", ProgressType.Text, Required: true, Description: "The connection to create and fill the sample tables on"),
            new("seed", ProgressType.Int, Default: "1", Description: "The variable `seed` the sample queries read"),
            new("scale", ProgressType.Text, Default: "", Description: "The variable `scale` the sample queries read (blank: the project's own)"),
            new("replace", ProgressType.Bool, Default: "false", Description: "Drop and recreate a sample table that exists"),
            new("confirm_replace", ProgressType.Text, Default: "", Description: "The sample tables (comma separated, `schema.table`) whose rows the person confirmed are replaced by generated ones; a table that holds rows and is not named stops the load"),
        ],
        Seeds =>
        [
            new("connection", ProgressType.Text, Required: true, Description: "The connection whose seed tables are made to hold the project's seeds"),
        ],
        Init =>
        [
            new("connection", ProgressType.Text, Required: true, Description: "The connection whose tracking tables and their schema name are created"),
            new("upgrade", ProgressType.Bool, Default: "false", Description: "Bring tracking tables of an older layout to this one first"),
        ],
        Publish =>
        [
            new("connection", ProgressType.Text, Required: true, Description: "The connection the project's and models' metadata is stored in"),
            new("models", ProgressType.Text, Default: "", Description: "Model selectors, comma separated (names, `tag:`, `kind:`, `+model`, ...); blank: every model"),
        ],
        KeyMapRepair =>
        [
            new("connection", ProgressType.Text, Required: true, Description: "The connection the map is kept on"),
            new("key", ProgressType.Text, Required: true, Description: "The key kept in a map (declared `method: key_map`)"),
            new("operation", ProgressType.Text, Required: true, Description: "add, set-text, remove or reseed"),
            new("value", ProgressType.Text, Default: "", Description: "The integer of the mapping"),
            new("text", ProgressType.Text, Default: "", Description: "The business key, as stored (the parts joined by U+001F); for add and set-text"),
            new("parts", ProgressType.Text, Default: "", Description: "The business key, one part per line; for add and set-text"),
            new("reason", ProgressType.Text, Required: true, Description: "Why; recorded in the repair log with the person"),
            new("force", ProgressType.Bool, Default: "false", Description: "remove: delete the mapping although a table holds its integer (recorded as forced)"),
            new("show_values", ProgressType.Bool, Default: "false", Description: "Show the business keys in the report of what changes"),
        ],
        _ => [],
    };

    /// <summary>The refusal of inputs that no command should be given (an option in the place of a name, a path in the place of an id), or null. Checked by the route before anything is queued and by the task before it runs.</summary>
    public static string? Refusal(string task, IReadOnlyDictionary<string, string> inputs)
    {
        string Get(string name) => inputs.TryGetValue(name, out var v) ? v : "";
        if (!Word.IsMatch(Get("connection"))) return "`connection` is a connection's name.";
        switch (task)
        {
            case ApplyPlan:
                if (!Word.IsMatch(Get("plan"))) return "`plan` is a plan's id (letters, digits, `-`, `_` and `.`).";
                if (Get("plan_text").Length > 900_000) return "`plan_text` is larger than 900 KB.";
                foreach (var objectName in Split(Get("allow_destructive"), ',')) if (!ObjectName.IsMatch(objectName)) return $"`allow_destructive` names `{objectName}`, which is not an object.";
                foreach (var consumer in Split(Get("allow_consumers"), ',')) if (consumer.StartsWith('-')) return $"`allow_consumers` names `{consumer}`, which is not a consumer.";
                foreach (var pin in Split(Get("input_pins"), '\n')) if (pin.StartsWith('-') || !pin.Contains('=')) return $"`input_pins` has `{pin}`; each is `[model.load.]name=value`.";
                return null;
            case Ack:
                if (Get("kind") is not ("drift" or "definition" or "history")) return "`kind` is drift, definition or history.";
                if (!ObjectName.IsMatch(Get("name"))) return "`name` is the object, the model or `model.column` that is acknowledged.";
                if (string.IsNullOrWhiteSpace(Get("reason"))) return "`reason` is required: an acknowledgement is recorded with who made it and why.";
                return null;
            case SampleData:
                if (Get("seed").Length > 0 && !int.TryParse(Get("seed"), out _)) return "`seed` is a whole number.";
                if (Get("scale").Length > 0 && !int.TryParse(Get("scale"), out _)) return "`scale` is a whole number.";
                foreach (var table in Split(Get("confirm_replace"), ',')) if (!ObjectName.IsMatch(table)) return $"`confirm_replace` names `{table}`, which is not a table.";
                return null;
            case Seeds:
            case Init:
                return null;
            case Publish:
                foreach (var selector in Split(Get("models"), ',')) if (selector.StartsWith('-')) return $"`models` names `{selector}`, which is not a model selector.";
                return null;
            case KeyMapRepair:
                if (BuildViews.KeyMapRefusal(inputs) is { } mapping) return mapping;
                if (!KeyMapOperations.Names.Contains(Get("operation"))) return $"`operation` is {string.Join(", ", KeyMapOperations.Names)}.";
                if (string.IsNullOrWhiteSpace(Get("reason"))) return "`reason` is required: a repair is recorded with who made it and why.";
                return null;
            default:
                return $"`{task}` is not an operation ({string.Join(", ", All)}).";
        }
    }

    private static IEnumerable<string> Split(string text, char separator) => text.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// The command line of the task: `connection deploy --apply-plan`, `connection deploy --ack`, `connection sample-data`, `connection init`, `connection publish`, `connection key-map repair`. A dry run is the command's own
    /// (`--dry-run`, and `init`, sample data and a repair without `--apply`); `publish` has none, so its job says what it would store and runs nothing. The task `seeds` runs no command: its job calls the seed load as a library.
    /// </summary>
    public static string[] Arguments(string task, IReadOnlyDictionary<string, string> inputs, string project, string? planFile, bool dryRun)
    {
        string Get(string name) => inputs.TryGetValue(name, out var v) ? v : "";
        var args = task switch
        {
            SampleData => new List<string> { "connection", "sample-data", Get("connection") },
            Init or Publish => ["connection", task, Get("connection")],
            KeyMapRepair => ["connection", "key-map", "repair", Get("connection"), Get("key")],
            _ => ["connection", "deploy", Get("connection")],
        };
        switch (task)
        {
            case ApplyPlan:
                args.Add("--apply-plan");
                args.Add(planFile ?? Get("plan"));
                if (bool.TryParse(Get("allow_risky"), out var risky) && risky) args.Add("--allow-risky");
                foreach (var o in Split(Get("allow_destructive"), ',')) { args.Add("--allow-destructive"); args.Add(o); }
                foreach (var c in Split(Get("allow_consumers"), ',')) { args.Add("--allow-consumer"); args.Add(c); }
                foreach (var pin in Split(Get("input_pins"), '\n')) args.Add("--input=" + pin);
                if (dryRun) args.Add("--dry-run");
                break;
            case Ack:
                args.Add("--ack");
                args.Add($"{Get("kind")}:{Get("name")}");
                args.Add("--reason=" + Get("reason"));
                break;
            case Init:
                if (bool.TryParse(Get("upgrade"), out var upgrade) && upgrade) args.Add("--upgrade");
                if (!dryRun) args.Add("--apply");
                break;
            case Publish:
                args.AddRange(Split(Get("models"), ','));
                break;
            case KeyMapRepair:
                args.Add("--operation");
                args.Add(Get("operation"));
                BuildViews.AddMapping(args, inputs);
                args.Add("--reason=" + Get("reason"));
                if (bool.TryParse(Get("force"), out var force) && force) args.Add("--force");
                if (bool.TryParse(Get("show_values"), out var values) && values) args.Add("--show-values");
                if (!dryRun) args.Add("--apply");
                break;
            default:
                if (int.TryParse(Get("seed"), out var seed)) { args.Add("--seed"); args.Add(seed.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
                if (int.TryParse(Get("scale"), out var scale)) { args.Add("--scale"); args.Add(scale.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
                if (bool.TryParse(Get("replace"), out var replace) && replace) args.Add("--replace");
                foreach (var table in Split(Get("confirm_replace"), ',')) { args.Add("--confirm-replace"); args.Add(table); }
                if (!dryRun) args.Add("--apply");
                break;
        }

        args.AddRange(["--project", project, "--format", "json"]);
        return [.. args];
    }

    /// <summary>
    /// Who the run is for: the person the Build server signed in, as the runner recorded it (<see cref="DbDataKit.Runner.Protocol.RunnerProtocolNames.RequestedByVariable"/>), else the run's own name. This is the value of
    /// <see cref="Actor.Variable"/> the command reads to name the one who applied a plan or acknowledged a block.
    /// </summary>
    public static string ActorOf(Func<string, string?> env, string package, string channel) =>
        env(DbDataKit.Runner.Protocol.RunnerProtocolNames.RequestedByVariable) is { Length: > 0 } asked ? asked : $"runner {package}/{channel}";
}
