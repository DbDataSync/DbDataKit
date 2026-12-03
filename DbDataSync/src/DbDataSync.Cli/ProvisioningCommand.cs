using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using DbDataKit.Catalog;
using DbDataKit.Cli;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Sql;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.Generic;
using DbDataKit.Sync.Provisioning;
using static DbDataKit.Sync.Provisioning.CachedProvisioningPlan;

namespace DbDataSync.Cli;

/// <summary>
/// <c>dbdatasync provisioning plan &lt;replication&gt; --from-cache</c> (plan 33 SC22j): the plan of what a replication needs of its two databases, made offline. The state of the target comes from the catalog cache of the project
/// (<c>catalog-cache.yaml</c> at the root of the repository, format <c>catalog-cache/2</c>, which has the databases, schemas, tables, columns and keys of each connection and where each was read, and no index or row) in place of the live catalog the server's planner reads, and the source's columns are the mapping's
/// own column cache. The statements are the product's own: <see cref="CreateTargetTablePlanner"/> and <see cref="AlterTargetTablePlanner"/>, which every driver's <see cref="IProvisioner"/> calls with its dialect, so the DDL shown is the DDL
/// the server would apply. It never opens a connection and writes nothing; <b>apply</b> stays the server's.
/// <para>
/// What it cannot say from a cache, it says: a reader that needs the source's cooperation (change tracking, a trigger, a logical slot) depends on settings of the live server, so that side is <c>unknown</c> with the reason; a connection or table the cache does not
/// hold is <c>unknown</c> (no entry for the connection) or planned as a create (the connection is cached and the table is not there).
/// </para>
/// </summary>
public static class ProvisioningCommand
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseLower, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    /// <summary>The <c>data</c> schema of the verb (<see cref="DataSchemas"/>), and the whole document <c>--json</c> prints.</summary>
    public static readonly string PlanSchema = DataSchemas.Object(
    [
        ("replication", DataSchemas.String),
        ("cache_generated_at", Nullable(DataSchemas.String)),
        ("cache_server", Nullable(DataSchemas.String)),
        ("mappings", DataSchemas.ListOf(DataSchemas.Object(
        [
            ("mapping", DataSchemas.String), ("source", Nullable(EndpointSchema)), ("target", Nullable(EndpointSchema)),
            ("source_plan", Nullable(SideSchema)), ("target_plan", Nullable(SideSchema)), ("excluded", Nullable(DataSchemas.String)),
        ], "mapping", "source", "target", "source_plan", "target_plan", "excluded"))),
    ], "replication", "cache_generated_at", "cache_server", "mappings");

    private static string EndpointSchema => DataSchemas.Object([("connection", DataSchemas.String), ("table", DataSchemas.String)], "connection", "table");

    private static string SideSchema => DataSchemas.Object(
    [
        ("action", DataSchemas.String), ("state", DataSchemas.String), ("warnings", DataSchemas.StringList),
        ("steps", DataSchemas.ListOf(DataSchemas.Object([("title", DataSchemas.String), ("command_text", DataSchemas.String), ("rationale", Nullable(DataSchemas.String)), ("scope", DataSchemas.String)], "title", "command_text", "rationale", "scope"))),
    ], "action", "state", "warnings", "steps");

    private static string Nullable(string schema) => $$"""{ "anyOf": [{{schema}}, { "type": "null" }] }""";

    public static Task<int> RunAsync(string[] args) => RunAsync(args, null);

    public static Task<int> RunAsync(string[] args, IDictionary<string, object?>? data)
    {
        if (args.Length == 0 || !string.Equals(args[0], "plan", StringComparison.OrdinalIgnoreCase)) return Task.FromResult(Usage());
        var rest = args[1..];
        if (rest.Length == 0 || rest[0].StartsWith("--", StringComparison.Ordinal)) return Task.FromResult(Usage());
        if (!CliOptions.Has(rest, "--from-cache"))
        {
            Console.Error.WriteLine("Planning from a live catalog is the server's: use the Provisioning card of the replication. This command plans offline, from the catalog cache of the repository: add --from-cache.");
            return Task.FromResult(2);
        }
        var repository = ScriptCommand.OpenRepository(rest);
        var repoRoot = DbDataSyncRoot.Resolve(rest);
        var name = rest[0];
        var path = Path.Combine(repoRoot, CatalogCache.FileName);
        if (!File.Exists(path))
        {
            Console.Error.WriteLine($"{CatalogCache.FileName} is not in {repoRoot}: refresh the catalog cache of the project first (the Catalog tab of the workspace).");
            return Task.FromResult(1);
        }
        var load = CatalogCache.Load(File.ReadAllText(path), CatalogCache.FileName);
        if (!load.Ok)
        {
            foreach (var d in load.Diagnostics) Console.Error.WriteLine($"{CatalogCache.FileName}:{d.Line}: {d.Code}: {d.Message}");
            return Task.FromResult(1);
        }
        ReplicationTaskConfig task;
        try { task = repository.LoadReplicationTask(name); }
        catch (FileNotFoundException) { Console.Error.WriteLine($"The replication '{name}' does not exist in {repoRoot}."); return Task.FromResult(1); }

        var report = Plan(repository, task, load.Cache!);
        if (data is not null) { data["replication"] = report.Replication; data["cache_generated_at"] = report.CacheGeneratedAt; data["cache_server"] = report.CacheServer; data["mappings"] = report.Mappings; }
        if (CliOptions.Has(rest, "--json")) Console.WriteLine(JsonSerializer.Serialize(report, Json));
        else WriteText(report);
        return Task.FromResult(0);
    }

    private static int Usage()
    {
        Console.Error.WriteLine("Usage: dbdatasync provisioning plan <replication> --from-cache [--repo <path>] [--json]");
        return 2;
    }

    /// <summary>The plan of every mapping of the replication, offline (<see cref="CachedProvisioningPlan"/>).</summary>
    public static PlanReport Plan(ConfigRepository repository, ReplicationTaskConfig task, CatalogCacheFile cache) => CachedProvisioningPlan.Plan(repository, task, cache);

    private static void WriteText(PlanReport report)
    {
        Console.WriteLine($"Provisioning plan of '{report.Replication}' from the catalog cache (made {report.CacheGeneratedAt}, by {report.CacheServer}); nothing was connected to.");
        foreach (var m in report.Mappings)
        {
            Console.WriteLine($"{m.Mapping}: {m.Source?.Connection}.{m.Source?.Table} -> {m.Target?.Connection}.{m.Target?.Table}");
            if (m.Excluded is not null) { Console.WriteLine($"  not planned: {m.Excluded}"); continue; }
            foreach (var side in new[] { ("source", m.SourcePlan), ("target", m.TargetPlan) })
            {
                if (side.Item2 is null) continue;
                Console.WriteLine($"  {side.Item1}: {side.Item2.Action} {side.Item2.State}");
                foreach (var step in side.Item2.Steps) Console.WriteLine($"    {step.Title}\n      {step.CommandText.ReplaceLineEndings(" ")}");
                foreach (var warning in side.Item2.Warnings) Console.WriteLine($"    note: {warning}");
            }
        }
    }
}
