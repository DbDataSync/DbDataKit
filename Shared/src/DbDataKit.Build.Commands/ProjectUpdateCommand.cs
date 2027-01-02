using ServerFacts = DbDataKit.Metadata.ServerFacts;
using System.Text;
using DbDataKit.Build.Core;
using DbDataKit.Build.Define;
using DbDataKit.Build.Execution;
using DbDataKit.Build.Models;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Build.Commands;

/// <summary>
/// `dbdatabuild project update [selectors]` (effect: target read-only, writes project files): the one command that brings in everything that comes from connections. It is `project model update` for every model
/// (the definitions from their queries, then the metadata of every mapped model and of the tables copies read from, from the connections they are on: `ConnectionCapture`) plus the dialect of each connection whose
/// server can say it, committed in <c>dialects.lock.yml</c> so that compile and the plans stay offline and a refresh can tell that the server has changed. `--offline` does only the part that needs no connection; `--check`
/// writes nothing and fails when anything would change. A connection whose read login is missing or that cannot be reached is said and skipped; the rest still updates.
/// With a catalog cache (<c>fromCache</c>, how the Workspace runs it on a draft) no connection is opened: the mapped models are compared with the tables the cache describes, and no dialect is asked, since only a server can say it.
/// </summary>
internal static class ProjectUpdateCommand
{
    /// <summary>For tests only: the way to a connection, in place of the real one, for the thread (async flow) that sets it.</summary>
    internal static readonly AsyncLocal<SessionOpener?> TestOpener = new();

    private sealed class Tally { public int Differences; }

    private sealed record DialectRow(string Connection, string Driver, string Status, string? Dialect, ServerFacts? Reported, string? ProfileHash, IReadOnlyList<string> Changes, string? Note, DialectLockEntry? Entry);

    public static int Run(CommandSpec spec, string root, string[] selectors, bool offline, bool check, FileInfo? answers, bool acceptInferred, TextWriter output, TextWriter error, Func<string, string?> env,
        SessionOpener? open = null, string? fromCache = null)
    {
        if (fromCache is not null) offline = true;
        if (check && (answers != null || acceptInferred)) { error.WriteLine("--check asks nothing and writes nothing, so it cannot be combined with --answers or --accept-inferred."); return CommandExit.Usage; }
        output.WriteLine($"{ProductInfo.Cli} {spec.Name}  |  effect: {spec.Effect.Describe()}  |  {spec.Marks}{(fromCache is not null ? " + reads the catalog cache" : offline ? "" : " + reads the connections")}  |  {(check ? "check: writes nothing" : "writes the project's files")}");
        var ctx = ProjectContext.Load(root);
        foreach (var d in ctx.Diagnostics.Where(d => d.Code is "DDB-457" or "DDB-459")) error.Diag(d);
        var selection = UpdateSelection.Resolve(ctx, selectors, error);
        if (selection == null) return CommandExit.Usage;
        output.Payload("mode", check ? "check" : "write");
        output.Payload("online", !offline);

        var exit = CommandExit.Ok;
        var tally = new Tally();
        var written = new List<string>();

        // ---- the part that needs no connection: the definitions of the models, from their queries ----
        var offlineExit = RunDefinitions(spec, ctx, selection, answers, acceptInferred, check, output, error, written, tally);
        if (offlineExit == CommandExit.Usage) return offlineExit;
        if (offlineExit != CommandExit.Ok) exit = CommandExit.Findings;

        // ---- the part that reads the connections ----
        if (fromCache is not null)
        {
            output.WriteLine("From the catalog cache: no connection was read, so no dialect was asked.");
            var cache = ConnectionCapture.LoadCache(root, fromCache, error, out var absent);
            if (cache is null) return absent ? CommandExit.Usage : CommandExit.Findings;
            output.Payload("catalog_cache", fromCache);
            var outcome = ConnectionCapture.GatherFromCacheAsync(ctx, selection, cache, fromCache).GetAwaiter().GetResult();
            exit = Capture(root, outcome, check, output, error, written, tally, exit);
        }
        else if (offline) output.WriteLine("Offline: no connection was read, so no dialect was asked and no mapped model was compared with its table.");
        else
        {
            var dialectExit = DialectsAsync(spec, ctx, selection, check, output, error, env, open ?? TestOpener.Value ?? ReadSession.OpenAsync, written, tally).GetAwaiter().GetResult();
            if (dialectExit != CommandExit.Ok) exit = CommandExit.Findings;
            // the metadata of the mapped models and of the tables copies read: the same code `project model update` runs
            var outcome = ConnectionCapture.GatherAsync(ctx, selection, env, open ?? TestOpener.Value ?? ReadSession.OpenAsync).GetAwaiter().GetResult();
            exit = Capture(root, outcome, check, output, error, written, tally, exit);
        }

        output.Payload("differences", tally.Differences);
        output.Payload("written", written);
        if (check && tally.Differences > 0)
        {
            output.WriteLine($"{tally.Differences} difference(s): the project is not up to date with its connections. Run `{ProductInfo.Cli} {spec.Name}{(offline ? " --offline" : "")}` to bring it up to date.");
            return CommandExit.Findings;
        }
        if (check && exit == CommandExit.Ok) output.WriteLine("Up to date: nothing would change.");
        if (!check && written.Count > 0 && exit == CommandExit.Ok) output.Next("project compile");
        return exit;
    }

    // the mapped models found, said and (unless checking) written; returns the exit with the capture's part in it
    private static int Capture(string root, CaptureOutcome outcome, bool check, TextWriter output, TextWriter error, List<string> written, Tally tally, int exit)
    {
        output.Payload("connections", outcome.Connections.Select(c => new { connection = c.Connection, driver = c.Driver, status = c.Status, reason = c.Reason }).ToList());
        output.Payload("mapped_models", ConnectionCapture.MappedModelsPayload(outcome));
        output.Payload("catalog_notes", outcome.Notes);
        var (captureExit, captureDifferences, captureWritten) = ConnectionCapture.Finish(root, outcome, check, null, output, error);
        tally.Differences += captureDifferences;
        written.AddRange(captureWritten);
        return captureExit != CommandExit.Ok && !check ? CommandExit.Findings : exit;
    }

    // ---- definitions: `project model update`'s own work, run through it ----

    private static int RunDefinitions(CommandSpec spec, ProjectContext ctx, UpdateSelection selection, FileInfo? answers, bool acceptInferred, bool check, TextWriter output, TextWriter error, List<string> written, Tally tally)
    {
        // the definitions that have a query: a copy and a mapped model have none to define from (their columns are the table's), and are the connections' part
        var paths = selection.Everything ? [] : ctx.Project.BuiltModels.Where(s => selection.Includes(s.Definition.Name) && !s.Definition.IsCopy && s.DefinitionFile.EndsWith(".yml", StringComparison.Ordinal)).Select(s => s.QueryFile).ToArray();
        if (!selection.Everything && paths.Length == 0) return CommandExit.Ok;
        if (!Directory.Exists(Path.Combine(ctx.Root, ProjectValidator.ModelsDir))) return CommandExit.Ok;      // a project with no models yet has no definitions to update
        var report = CommandReport.Create(true, spec.Name, TextWriter.Null, TextWriter.Null);
        var exit = DefineCommand.Run(spec, ctx.Root, paths, answers, write: !check, check, acceptInferred, report.Output, report.Error, TextReader.Null, interactive: false);
        foreach (var line in report.MessageLines.Skip(1)) if (!line.StartsWith("Config:", StringComparison.Ordinal)) output.WriteLine(line);
        foreach (var line in report.ErrorLines) error.WriteLine(line);
        foreach (var d in report.Diagnostics) error.Diag(d);
        if (exit == CommandExit.Usage) return exit;
        var count = report.Data.TryGetValue("differences", out var diff) && diff is int n ? n : 0;
        tally.Differences += count;
        if (report.Data.TryGetValue("written", out var files) && files is IEnumerable<string> list) written.AddRange(list);
        output.Payload("definitions", new
        {
            checked_models = report.Data.TryGetValue("definitions", out var defs) && defs is int c ? (int?)c : null,
            models = report.Data.GetValueOrDefault("models"),
        });
        return exit;
    }

    // ---- dialects ----

    private static async Task<int> DialectsAsync(CommandSpec spec, ProjectContext ctx, UpdateSelection selection, bool check, TextWriter output, TextWriter error, Func<string, string?> env, SessionOpener open,
        List<string> written, Tally tally)
    {
        var config = ctx.Config;
        var inScope = selection.Everything ? config.Connections.Where(c => c.Value.DeclaredKind != null).Select(c => c.Key).ToHashSet(StringComparer.Ordinal) : selection.ConnectionsOf(ctx).ToHashSet(StringComparer.Ordinal);
        var rows = new List<DialectRow>();
        var entries = config.Connections.Values.Where(c => c.DialectLock != null).ToDictionary(c => c.Name, c => c.DialectLock!, StringComparer.Ordinal);
        var kept = new Dictionary<string, DialectLockEntry>(entries, StringComparer.Ordinal);
        var exit = CommandExit.Ok;

        foreach (var connection in config.Connections.Values.Where(c => c.DeclaredKind != null && inScope.Contains(c.Name)).OrderBy(c => c.Name, StringComparer.Ordinal))
        {
            var kind = connection.Kind;
            if (!kind.DialectIsDiscoverable)
            {
                rows.Add(new(connection.Name, kind.Driver, kind.DialectDeclared && kind.Driver is EngineNames.Odbc or EngineNames.FlightSql ? "explicit" : "nothing_to_discover", kind.Dialect, null, null, [],
                    kind.Driver == EngineNames.FlightSql ? $"`engine` names the dialect (`{kind.Dialect}`), which always wins; the server was not asked" : $"{kind.Driver} has nothing to discover beyond what `engine` says (dialect `{kind.Dialect}`)", null));
                kept.Remove(connection.Name);      // an explicit keyword wins: a stale entry is dropped
                continue;
            }
            var (login, missing) = LoginSettings.FromEnvironment(connection, Login.Read, env);
            if (login == null) { rows.Add(Skipped(connection, connection.OdbcProxy is null ? $"its read login is not set ({LoginSettings.VariableName(connection.Name, Login.Read)}), so its server was not asked; the committed dialect, if any, is kept" : missing!.Found)); continue; }
            ServerFacts? facts;
            try
            {
                await using var session = await open(login, default);
                facts = await session.ServerFactsAsync();
            }
            catch (GateRefusedException ex) { rows.Add(Skipped(connection, ex.Diagnostic.Found)); continue; }
            catch (Exception ex) when (ex is not OperationCanceledException) { rows.Add(Skipped(connection, $"it could not be reached ({Execution.Failures.Describe(ex)}), so its server was not asked; the committed dialect, if any, is kept")); continue; }
            var note = facts == null ? "the server does not implement GetSqlInfo, so it says nothing about itself" : facts.IsEmpty() ? "the server answered GetSqlInfo with nothing the tool reads" : null;
            facts ??= FlightServerFacts.Nothing;
            var chosen = DialectDiscovery.Choose(facts, config.Dialects);
            var entry = DialectLockEntry.From(connection.Name, facts, chosen);
            entries.TryGetValue(connection.Name, out var committed);
            var changes = committed == null ? [] : DialectLockComparison.Differences(committed, chosen, facts).ToList();
            var versionOnly = committed != null && changes.Count == 0 && !committed.SameContentAs(entry);
            var status = committed == null ? "new" : changes.Count > 0 ? "changed" : versionOnly ? "version_changed" : "unchanged";
            kept[connection.Name] = entry;
            rows.Add(new(connection.Name, kind.Driver, status, chosen.Dialect, facts, entry.Hash, changes, string.Join("; ", new[] { note }.Concat(chosen.Reasons.Select(r => r)).Where(x => x != null)), entry));
        }
        // an entry for a connection the project no longer has, or that now names its dialect, goes (an entry for one out of scope stays)
        foreach (var gone in kept.Keys.Where(k => !config.Connections.TryGetValue(k, out var c) || !c.Kind.DialectIsDiscoverable).ToList()) kept.Remove(gone);
        foreach (var gone in entries.Keys.Where(k => !config.Connections.ContainsKey(k)).ToList()) { kept.Remove(gone); rows.Add(new(gone, EngineNames.FlightSql, "removed", null, null, null, [], "the project has no such connection any more", null)); }

        // ---- say what was found ----
        output.WriteLine();
        output.WriteLine("Dialects:");
        if (rows.Count == 0) output.WriteLine("  no connection in scope");
        foreach (var r in rows)
        {
            var what = r.Status switch
            {
                "new" => $"found: {Describe(r)}",
                "changed" => $"CHANGED: {Describe(r)} ({string.Join("; ", r.Changes)})",
                "version_changed" => $"unchanged, the server's version is now {r.Reported?.ProductVersion ?? "unreported"}",
                "unchanged" => $"unchanged: {Describe(r)}",
                _ => r.Note ?? r.Status,
            };
            output.WriteLine($"  {r.Connection,-18} {r.Driver,-9} {what}");
            if (r.Status is "new" or "changed" or "unchanged" && r.Note is { Length: > 0 } n) output.WriteLine($"  {"",-18} {"",-9} ({n})");
        }
        if (rows.Any(r => r.Driver is EngineNames.Odbc or EngineNames.DuckDb or EngineNames.SqlServer or EngineNames.Postgres or EngineNames.Fabric && r.Status == "nothing_to_discover"))
            output.WriteLine("  (ODBC, DuckDB and the built-in engines have nothing to discover beyond what `engine` and the driver say; only a Flight SQL server is asked.)");

        // ---- the committed file ----
        var path = Path.Combine(ctx.Root, ProductInfo.DialectLockFile);
        var existing = File.Exists(path) ? File.ReadAllText(path) : null;
        var fileStatus = "unchanged";
        string? newText = kept.Count == 0 ? null : DialectLockFile.Render(kept.Values);
        if (existing != newText && !(existing == null && newText == null))
            fileStatus = existing == null ? "new" : newText == null ? "removed" : "changed";
        // a file that did not load (DDB-457) is rewritten from the servers only when every connection in it was asked again; otherwise it is left alone
        var damaged = ctx.Diagnostics.Any(d => d.Code == "DDB-457");
        if (damaged && rows.Any(r => r.Status == "skipped")) { fileStatus = "unchanged"; newText = existing; }
        output.Payload("dialects", rows.Select(r => new
        {
            connection = r.Connection, driver = r.Driver, status = r.Status, dialect = r.Dialect, profile_hash = r.ProfileHash,
            server = r.Reported?.ProductName, server_version = r.Reported?.ProductVersion, identifier_quote = r.Reported?.QuoteOpen, identifier_case = r.Reported?.StoredCaseWord, read_only = r.Reported?.ReadOnly,
            changes = r.Changes, note = r.Note,
        }).ToList());
        output.Payload("dialects_file", new { path = ProductInfo.DialectLockFile, status = fileStatus });
        if (fileStatus != "unchanged")
        {
            output.WriteLine();
            output.Write(UnifiedDiff.Create(existing, newText ?? "", ProductInfo.DialectLockFile));
            if (newText == null) output.WriteLine($"{ProductInfo.DialectLockFile} would be deleted: no connection needs an entry.");
            var meaningful = rows.Count(r => r.Status is "new" or "changed" or "removed");
            if (check)
            {
                if (meaningful > 0 || fileStatus is "new" or "removed" || damaged)
                {
                    foreach (var r in rows.Where(r => r.Status is "new" or "changed" or "removed"))
                        error.Diag(new Diagnostic(DiagnosticCatalog.ProjectUpdateDiffers, new(ProductInfo.DialectLockFile, 0, 0), r.Status switch
                        {
                            "new" => $"{ProductInfo.DialectLockFile} has no entry for `{r.Connection}`, whose server reports the dialect `{r.Dialect}`.",
                            "changed" => $"The server of `{r.Connection}` now reports a different dialect than {ProductInfo.DialectLockFile} says: {string.Join("; ", r.Changes)}.",
                            _ => $"{ProductInfo.DialectLockFile} has an entry for `{r.Connection}`, which the project does not use.",
                        }));
                    tally.Differences += Math.Max(meaningful, 1);
                }
            }
            else
            {
                if (newText == null) File.Delete(path);
                else
                {
                    var problem = DefinitionFile.WriteIfUnchanged(path, ProductInfo.DialectLockFile, existing == null ? null : DefinitionFile.Hash(File.ReadAllBytes(path)), newText);
                    if (problem != null) { error.Diag(problem); return CommandExit.Findings; }
                }
                written.Add(ProductInfo.DialectLockFile);
                output.WriteLine(newText == null ? $"Deleted {ProductInfo.DialectLockFile}." : $"Wrote {ProductInfo.DialectLockFile}. Commit it: compile and the plans read it, and a refresh fails the origin if the server stops agreeing with it.");
            }
        }
        else if (rows.Any(r => r.Status == "skipped") == false) output.WriteLine($"{ProductInfo.DialectLockFile} is up to date.");
        return exit;
    }

    private static DialectRow Skipped(ConnectionConfig connection, string reason) =>
        new(connection.Name, connection.Kind.Driver, "skipped", connection.DialectLock?.Dialect, null, connection.DialectLock?.Hash, [], reason, null);

    private static string Describe(DialectRow r) =>
        $"dialect `{r.Dialect}`{(r.Reported?.ProductName is { } s ? $" (server {s}{(r.Reported.ProductVersion is { } v ? " " + v : "")})" : "")}";
}
