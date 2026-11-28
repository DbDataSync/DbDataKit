using DbDataBuild.Core;
using DbDataKit.Cli;

namespace DbDataBuild.Cli;

/// <summary>The groups the commands sit under, with what each is for.</summary>
public static class CommandGroups
{
    public static readonly IReadOnlyDictionary<string, string> Descriptions = new Dictionary<string, string>
    {
        ["project"] = "Work on the project: its files, never a database",
        ["project model"] = "Create and update models",
        ["project show"] = "Read-only views of the project",
        ["project tests"] = "The project's tests",
        ["project file"] = "Read and change single files of the project, confined to its tree and guarded by content hashes",
        ["dashboard"] = "Dashboards: the files of a project's dashboards/ folder",
        ["report"] = "Reports: the files of a project's reports/ folder",
        ["semantic"] = "Ask a published semantic model on a Gateway: what it offers, a query, what a query would run, the values of an attribute (as the person whose token is in DBDATAKIT_GATEWAY_TOKEN)",
        ["connection"] = "Work on a database the project is built on",
        ["connection key-map"] = "The map of a key kept in the target (method: key_map): read it, and an administrator's audited repair of it",
        ["ui"] = "Interfaces: the terminal screens, the web page, the server for AI agents",
        ["help"] = "Reference: explain a diagnostic code, the support matrix, the dialects of read-only origins",
    };
}

/// <summary>The full command surface as data. A test asserts every command declares an effect class.</summary>
public static class CommandSpecs
{
    public static readonly IReadOnlyList<CommandSpec> All =
    [
        new("project create", EffectClass.RepoFilesOnly, "List the project templates built in, or create a ready-to-run project from one", true, "", "P⇒P"),
        new("project model create", EffectClass.RepoFilesOnly, "Create a model to start from: a definition and a placeholder query that runs, in the project's layout (a view, a full table, or an incremental one)", true, "", "P⇒P"),
        new("project model update", EffectClass.TargetReadOnly, "Generate or update model definition files from the models' queries, and the mapped models (and the tables copies read) from their tables on the connections they are on; --offline reads no connection, --check writes nothing", true, "", "C→P"),
        new("project compile", EffectClass.RepoFilesOnly, "Validate the project and write what is compiled from it (rendered/): the lowered queries and the load scripts per connection", true, "", "P⇒P"),
        new("project tests run", EffectClass.OfflineOnly, "Run the project's tests: metadata rules (DuckDB SQL over the metadata views) in tests/metadata/ and model tests (given rows, expected rows) in tests/models/", true, "", "P→"),
        new("project tests list", EffectClass.OfflineOnly, "List the project's tests with their kind, severity and tags (nothing is run)", true, "", "P→"),
        new("project sample", EffectClass.OfflineOnly, "Run models on generated or supplied sample data, offline", true, "", "P→"),
        new("project sample-data", EffectClass.RepoFilesOnly, "Run the sample queries (samples/: DuckDB queries that generate the rows of the mapped models) into a DuckDB file", true, "", "P⇒P"),
        new("project import", EffectClass.TargetReadOnly, "Export tables and views from a connection as mapped models (models/), so models over them bind offline (writes files only with --write)", true, "", "C→P"),
        new("project update", EffectClass.TargetReadOnly, "Bring in everything that comes from connections: the definitions of the models, the metadata of the mapped models and of the tables copies read (columns, types, keys, indexes), and the dialect each Flight SQL server reports, committed in dialects.lock.yml; --offline reads no connection, --check writes nothing", true, "", "C→P"),
        new("project show loads", EffectClass.OfflineOnly, "Print the model x connection x operation pairing table", true, "", "P→"),
        new("project show graph", EffectClass.OfflineOnly, "Show the dependency graph (which table each model reads), column lineage, or a diagram of it; selectors pick the part to show", true, "", "P→"),
        new("project show metadata", EffectClass.OfflineOnly, "Print everything the tool knows about the project and its models (use --format json)", true, "", "P→"),
        new("project show semantic", EffectClass.OfflineOnly, "Show the semantic models of the project (semantic/): the connections they read, what each attribute and measure is bound to (connection, model, column), the generated physical layer, relationships and hierarchies", true, "", "P→"),
        new("dashboard new", EffectClass.RepoFilesOnly, "Create a dashboard to start from in dashboards/: a reflow layout of twelve columns with one text widget, the Views editor's New made valid; an existing file is never overwritten", true, "", "P⇒P"),
        new("report new", EffectClass.RepoFilesOnly, "Create a report to start from in reports/: an A4 paged layout with one section and one text widget, the Views editor's New made valid; an existing file is never overwritten", true, "", "P⇒P"),
        new("dashboard validate", EffectClass.OfflineOnly, "Check the dashboard files of the project (dashboards/, or the files named) as the views loader reads them and against the project's semantic models: each finding has its file, line and column; a report file is refused as a report", true, "", "P→"),
        new("report validate", EffectClass.OfflineOnly, "Check the report files of the project (reports/, or the files named) as the views loader reads them and against the project's semantic models: each finding has its file, line and column; a dashboard file is refused as a dashboard", true, "", "P→"),
        new("project show refresh", EffectClass.OfflineOnly, "Read the compiled refresh plans (offline): the plans of each connection, or one plan with its members in the order they run, the inputs each load takes and where each default comes from, what each load waits for (the dependency graph the loads file carries, with model kinds and depth), what was left out and the hashes", true, "", "P→"),
        new("project show plan", EffectClass.OfflineOnly, "Read plan files (offline, nothing applied): list a project's plans, or show one with its steps, risk, exact statements, report and what applying it would need to be allowed", true, "", "P→"),
        new("project file list", EffectClass.OfflineOnly, "List the files of the project (or of a folder in it) with their size and content hash; the way a console or an agent sees the tree", true, "", "P→"),
        new("project file read", EffectClass.OfflineOnly, "Print one text file of the project with its content hash (confined to the project tree)", true, "", "P→"),
        new("project file write", EffectClass.RepoFilesOnly, "Write one text file of the project: --expect-hash names the version the change is based on and a different one is refused, --create is for a file that does not exist yet", true, "", "P⇒P"),
        new("project file move", EffectClass.RepoFilesOnly, "Move or rename one file of the project; --expect-hash names the version moved, and a destination that exists is refused", true, "", "P⇒P"),
        new("project file delete", EffectClass.RepoFilesOnly, "Delete one file of the project; --expect-hash names the version deleted", true, "", "P⇒P"),
        new("project publish", EffectClass.RepoFilesOnly, "Write the committed files of the project (rendered/, never recompiled) to --out as a runner's definition package: one task per refresh plan with its schedule, connection slots and limits. Nothing is sent: the console deploys the package to a runner (the Workspace's publish, or \"Publish a package from files\" on the Runner's Packages screen); --server, --code and --promote-from answer so. --to gateway --out writes the compiled semantic models and the data-source documents (no login) a Gateway publish would send", true, "", "P→"),
        new("project agent-kit", EffectClass.RepoFilesOnly, "Install the skill and JSON Schemas an AI coding agent needs to work in a project (lists them unless --write)", true, "", "P⇒P"),
        new("connection inspect", EffectClass.TargetReadOnly, "Can the tool use this connection, and if not, why: whether each login is set, connects and as whom, what it may do, whether the tracking tables are ready, which schema names the models use exist", true, "inspect", "C→"),
        new("connection init", EffectClass.TrackingTablesOnly, "Create the tracking tables and their schema name (prints the script; --apply runs it)", true, "", "P⇒T"),
        new("connection status", EffectClass.TargetReadOnly, "Where a connection stands: drift, blocks, what a deploy would do", true, "inspect", "C→"),
        new("connection deploy", EffectClass.TargetWrites, "Change a connection's structure to match the models: plan with questions, show the plan, apply it (--write-plan stops after writing the plan; --apply-plan applies a written one; --ack records a decision)", true, "deploy", "P⇒S"),
        new("connection refresh", EffectClass.TargetDataWrites, "Run the loads of a refresh plan that project compile wrote (the plan default unless one is named, all of it or the members the selectors choose), or one load named model.load, as an event of its own: it checks what refresh.check says first, never changes structure, and leaves what a refresh cannot run to a deploy", true, "refresh", "P⇒D"),
        new("connection monitor", EffectClass.TargetReadOnly, "The events (deploys and refreshes), DDL and load history, recorded shapes, and what needs attention; with a refresh plan named, that plan's runs and each member's last success and failure", true, "inspect", "C→"),
        new("connection compare", EffectClass.TargetReadOnly, "Compare the data of two tables, of one connection or across connections and engines (by digests): schemas, row counts and a key-based row diff (values are read only with --show-values)", true, "inspect", "C→"),
        new("connection check", EffectClass.TargetReadOnly, "Run the data checks generated from the semantic models (semantic/) against a connection: each hierarchy level has one parent per member, every key of a relationship exists on its one side, and the one side's keys are unique (counts only unless --show-values)", true, "inspect", "C→"),
        new("connection sample-data", EffectClass.TargetWrites, "Create the sample tables (the mapped models) on a connection and fill them from the sample queries (prints what it would do unless --apply)", true, "", "P⇒S"),
        new("connection key-map show", EffectClass.TargetReadOnly, "Read the map of a key kept in the target (method: key_map): how many mappings it has, the largest integer and where the identity is; with --show-values the mappings, filtered by --value, --text, --part or --contains", true, "inspect", "C→"),
        new("connection key-map repair", EffectClass.TargetWrites, "An administrator's repair of a key map, one explicit operation (add a missing mapping, set the text of a mapping, remove a mapping nothing uses, reseed the identity): a dry run unless --apply, which needs --reason, writes in one transaction and records who, when and before/after in the repair log beside the map", true, "", "C⇒D"),
        new("connection publish", EffectClass.TrackingTablesOnly, "Store the project and model metadata as JSON in the connection for introspection", true, "", "P⇒T"),
        new("semantic describe", EffectClass.OfflineOnly, "What a semantic model published to a paired Gateway offers: its dimensions, attributes, measures, hierarchies and saved queries (read as the person whose token is in DBDATAKIT_GATEWAY_TOKEN)", true, "", "—"),
        new("semantic query", EffectClass.OfflineOnly, "Run a semantic query on a published model: semantic SQL (--sql) or a request (--request, JSON); read as the caller, at most --max-rows rows", true, "", "—"),
        new("semantic explain", EffectClass.OfflineOnly, "What a semantic query would run on the sources, one row per scan, without running it", true, "", "—"),
        new("semantic members", EffectClass.OfflineOnly, "The values an attribute of a published model takes, to choose a parameter's value from", true, "", "—"),
        new("ui terminal", EffectClass.OfflineOnly, "Interactive terminal interface: choose, plan and run operations (each action it runs declares its own effect)", true, "", "—"),
        new("ui mcp", EffectClass.OfflineOnly, "Model Context Protocol server on standard input and output: the commands as tools for an AI agent, the agent kit as resources (each tool it offers declares its own effect; commands that change a connection are offered only with --allow-writes)", true, "", "—"),
        new("help code", EffectClass.OfflineOnly, "Long-form explanation of a diagnostic code", true, "", "—"),
        new("help matrix", EffectClass.OfflineOnly, "Print the support matrix and portability report", true, "", "—"),
        new("help dialects", EffectClass.OfflineOnly, "What a dialect profile is: its fields, the built-in dialects, how to add one for a system behind odbc or flightsql (with an example)", true, "", "—"),
    ];
}
