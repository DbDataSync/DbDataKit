using System.Text.RegularExpressions;
using DbDataKit.Runner;
using DbDataKit.Jobs;
using DbDataKit.State;
using DbDataKit.Tracking.Build;

namespace DbDataKit.Build.Commands.Runner;

/// <summary>
/// The person-driven operations of Build as manual-only runner tasks: make a deploy plan (which reads and writes nothing), and the writes: apply a plan, acknowledge a block, load sample data, load the seeds, create or upgrade the tracking tables (`connection init`), store the project's metadata in the
/// connection (`connection publish`) and repair a key map (`connection key-map repair`) (no write login on a server: every person-driven write is a manual runner task). What each task runs is the command
/// of the same name in the task process, with the command's own class (<see cref="Call"/>) (the seed load, which has no command, calls the library instead), so the statements, the gate, the tracking rows and the refusals are exactly what the command line gives; what is new is who the run is for (the person who
/// asked for it, <see cref="Actor.Variable"/> from the run's record) and where the login comes from (the runner's binding of the slot, never a server's store). Task names have no hyphen, which every refresh task's name has
/// (`connection-plan`), so a plan can never be mistaken for one of these.
/// </summary>
public static class BuildOperations
{
    public const string DeployPlan = "deploy_plan";
    public const string ApplyPlan = DbDataKit.Lineage.ApplyPlanContract.Task;
    public const string Ack = "ack";
    public const string SampleData = "sample_data";
    public const string Seeds = "seeds";
    public const string Init = "init";
    public const string Publish = "publish";
    public const string KeyMapRepair = "key_map_repair";

    public static IReadOnlyList<string> All { get; } = [DeployPlan, ApplyPlan, Ack, SampleData, Seeds, Init, Publish, KeyMapRepair];

    /// <summary>The step a command's document is recorded under, so the run's result holds what the command printed (for <see cref="Seeds"/>, which runs no command, the document of its load).</summary>
    public const string StepName = DbDataKit.Lineage.ApplyPlanContract.ResultStep;

    /// <summary>Whether the task records its document as <see cref="StepName"/>: every operation does, the seeds the document of their load.</summary>
    public static bool RecordsDocument(string task) => All.Contains(task);

    /// <summary>
    /// The operations that create, alter or drop tables, which declare the capability <c>ddl</c>: a runner starts them only with a person's approval of the exact statements, and the task runs only those. The statements of
    /// <see cref="ApplyPlan"/> are the plan's text; those of <see cref="Init"/>, <see cref="SampleData"/> and <see cref="Seeds"/> are what their dry run reports as <c>statementText</c>.
    /// Design: docs/publishing.md#runs-of-a-deployed-build
    /// </summary>
    public static bool ChangesStructure(string task) => task is ApplyPlan or Init or SampleData or Seeds;

    /// <summary>The statements a command's document lists (<c>statements</c>, each with its <c>text</c>), as one text (<see cref="RunnerProtocol.StatementsText"/>); null when it lists none.</summary>
    public static string? StatementTextOf(System.Text.Json.JsonDocument document)
    {
        var at = document.RootElement;
        if (at.ValueKind == System.Text.Json.JsonValueKind.Object && at.TryGetProperty("data", out var data) && data.ValueKind == System.Text.Json.JsonValueKind.Object) at = data;
        if (at.ValueKind != System.Text.Json.JsonValueKind.Object || !at.TryGetProperty("statements", out var list) || list.ValueKind != System.Text.Json.JsonValueKind.Array) return null;
        return RunnerProtocol.StatementsText(list.EnumerateArray()
            .Select(s => s.ValueKind == System.Text.Json.JsonValueKind.Object && s.TryGetProperty("text", out var text) ? text.GetString() ?? "" : s.GetString() ?? ""));
    }

    /// <summary>What an apply's document says of the columns its plan takes away (<see cref="DbDataKit.Lineage.ApplyPlanContract"/>); null when it says nothing.</summary>
    private static System.Text.Json.Nodes.JsonObject? ContractOf(System.Text.Json.JsonDocument document)
    {
        var at = document.RootElement;
        if (at.ValueKind == System.Text.Json.JsonValueKind.Object && at.TryGetProperty("data", out var data) && data.ValueKind == System.Text.Json.JsonValueKind.Object) at = data;
        return at.ValueKind == System.Text.Json.JsonValueKind.Object && at.TryGetProperty(DbDataKit.Lineage.ApplyPlanContract.Property, out var contract) && contract.ValueKind == System.Text.Json.JsonValueKind.Object
            ? System.Text.Json.Nodes.JsonNode.Parse(contract.GetRawText()) as System.Text.Json.Nodes.JsonObject
            : null;
    }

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
        // the statements a person approves to run the task for real, read from its dry run
        if (ChangesStructure(task) && StatementTextOf(document) is { } statements) named["statementText"] = statements;
        // the columns a plan takes away, kept whole beside a document recorded only in part: the control service reads them before it starts the approved run
        if (task == ApplyPlan && ContractOf(document) is { } contract) named[DbDataKit.Lineage.ApplyPlanContract.Property] = contract;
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
        DeployPlan =>
        [
            new("connection", ProgressType.Text, Required: true, Description: "The connection the plan is made for: the target the channel binds to its slot is read"),
            new("answers", ProgressType.Text, Default: "", Description: "The text of an answers file: the choices for the questions a plan asks. A question it does not answer is returned, and no plan is made"),
        ],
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
            case DeployPlan:
                return Get("answers").Length > 900_000 ? "`answers` is larger than 900 KB." : null;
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
    /// The command line of the task: `connection deploy --write-plan` (<c>deploy_plan</c>), `connection deploy --apply-plan`, `connection deploy --ack`, `connection sample-data`, `connection init`, `connection publish`, `connection key-map repair`. A dry run is the command's own
    /// (`--dry-run`, and `init`, sample data and a repair without `--apply`); `publish` has none, so its job says what it would store and runs nothing. The task `seeds` runs no command: its job calls the seed load as a library.
    /// </summary>
    public static string[] Arguments(string task, IReadOnlyDictionary<string, string> inputs, string project, string? planFile, bool dryRun) => [.. Call(task, inputs, project, planFile, dryRun).Arguments];

    /// <summary>The command of an operation (every one but <see cref="Seeds"/>): its command line and the call that runs it, written together from the inputs.</summary>
    public static BuildCall Call(string task, IReadOnlyDictionary<string, string> inputs, string project, string? planFile, bool dryRun, string? answersFile = null, string? planDirectory = null)
    {
        string Get(string name) => inputs.TryGetValue(name, out var v) ? v : "";
        var connection = Get("connection");
        var args = new List<string>();
        string command;
        Func<CommandSpec, TextWriter, TextWriter, Func<string, string?>, int> body;
        switch (task)
        {
            case ApplyPlan:
            {
                var plan = planFile ?? Get("plan");
                var risky = BuildCall.Flag(Get("allow_risky"));
                var destructive = Split(Get("allow_destructive"), ',').ToArray();
                var consumers = Split(Get("allow_consumers"), ',').ToArray();
                var pins = Split(Get("input_pins"), '\n').ToArray();
                command = "connection deploy";
                args.AddRange(["connection", "deploy", connection, "--apply-plan", plan]);
                if (risky) args.Add("--allow-risky");
                foreach (var o in destructive) { args.Add("--allow-destructive"); args.Add(o); }
                foreach (var c in consumers) { args.Add("--allow-consumer"); args.Add(c); }
                foreach (var pin in pins) args.Add("--input=" + pin);
                if (dryRun) args.Add("--dry-run");
                body = (spec, o, e, env) => DeployCommand.Run(spec, project, connection, [], null, false, null, [], [], [], false, new FileInfo(plan), null, null, risky, destructive, false, dryRun, false, pins,
                    o, e, TextReader.Null, false, env, consumers);
                break;
            }
            case DeployPlan:
            {
                // the plan is always written to a directory of the run: without one, a project that keeps its plans in the database would be written to
                var directory = planDirectory ?? throw new ArgumentException("A deploy plan is written to a directory the caller names.", nameof(planDirectory));
                command = "connection deploy";
                args.AddRange(["connection", "deploy", connection, "--write-plan", "--out", directory]);
                if (answersFile is not null) args.AddRange(["--answers", answersFile]);
                body = (spec, o, e, env) => DeployCommand.Run(spec, project, connection, [], answersFile is null ? null : new FileInfo(answersFile), false, new DirectoryInfo(directory), [], [], [], true, null, null, null, false, [], false, false, false, [],
                    o, e, TextReader.Null, false, env);
                break;
            }
            case Ack:
            {
                var ack = $"{Get("kind")}:{Get("name")}";
                var reason = Get("reason");
                command = "connection deploy";
                args.AddRange(["connection", "deploy", connection, "--ack", ack, "--reason=" + reason]);
                body = (spec, o, e, env) => DeployCommand.Run(spec, project, connection, [], null, false, null, [], [], [], false, null, ack, reason, false, [], false, false, false, [], o, e, TextReader.Null, false, env);
                break;
            }
            case Init:
            {
                var upgrade = BuildCall.Flag(Get("upgrade"));
                command = "connection init";
                args.AddRange(["connection", "init", connection]);
                if (upgrade) args.Add("--upgrade");
                if (!dryRun) args.Add("--apply");
                body = (spec, o, e, env) => InitCommand.Run(spec, project, connection, !dryRun, upgrade, o, e, env);
                break;
            }
            case Publish:
            {
                var models = Split(Get("models"), ',').ToArray();
                command = "connection publish";
                args.AddRange(["connection", "publish", connection, .. models]);
                body = (spec, o, e, env) => PublishMetadataCommand.Run(spec, project, connection, models, o, e, env);
                break;
            }
            case KeyMapRepair:
            {
                var key = Get("key");
                var operation = Get("operation");
                var reason = Get("reason");
                var force = BuildCall.Flag(Get("force"));
                var values = BuildCall.Flag(Get("show_values"));
                var (value, text, parts) = BuildViews.Mapping(inputs);
                command = "connection key-map repair";
                args.AddRange(["connection", "key-map", "repair", connection, key, "--operation", operation]);
                BuildViews.AddMapping(args, inputs);
                args.Add("--reason=" + reason);
                if (force) args.Add("--force");
                if (values) args.Add("--show-values");
                if (!dryRun) args.Add("--apply");
                body = (spec, o, e, env) => KeyMapCommand.Repair(spec, project, connection, key, operation, value, text, parts, reason, force, values, !dryRun, o, e, env);
                break;
            }
            default:
            {
                var seed = BuildCall.Number(Get("seed"));
                var scale = BuildCall.Number(Get("scale"));
                var replace = BuildCall.Flag(Get("replace"));
                var confirm = Split(Get("confirm_replace"), ',').ToArray();
                command = "connection sample-data";
                args.AddRange(["connection", "sample-data", connection]);
                if (seed is { } s) { args.Add("--seed"); args.Add(s.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
                if (scale is { } sc) { args.Add("--scale"); args.Add(sc.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
                if (replace) args.Add("--replace");
                foreach (var table in confirm) { args.Add("--confirm-replace"); args.Add(table); }
                if (!dryRun) args.Add("--apply");
                body = (spec, o, e, env) => LoadSampleDataCommand.Run(spec, project, connection, seed ?? LoadSampleDataCommand.DefaultSeed, scale, replace, !dryRun, o, e, env, confirm);
                break;
            }
        }

        args.AddRange(["--project", project, "--format", "json"]);
        return new BuildCall(command, args, body);
    }

    /// <summary>
    /// Who the run is for: the person who asked for it, as the runner recorded it (<see cref="DbDataKit.Runner.Protocol.RunnerProtocolNames.RequestedByVariable"/>), else the run's own name. This is the value of
    /// <see cref="Actor.Variable"/> the command reads to name the one who applied a plan or acknowledged a block.
    /// </summary>
    public static string ActorOf(Func<string, string?> env, string package, string channel) =>
        env(DbDataKit.Runner.Protocol.RunnerProtocolNames.RequestedByVariable) is { Length: > 0 } asked ? asked : $"runner {package}/{channel}";
}
