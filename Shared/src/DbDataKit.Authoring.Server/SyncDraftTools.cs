using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DbDataKit.Authoring;
using DbDataKit.Catalog;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Provisioning;

namespace DbDataKit.Authoring.Server;

/// <summary>What one of Sync's offline reads of a draft came to: whether it answered, the findings that stopped it (Sync's own words) and its answer as a document.</summary>
public sealed record DraftToolResult(bool Ok, IReadOnlyList<ProjectDiagnostic> Diagnostics, JsonNode? Data);

/// <summary>
/// What a Sync draft can do beyond being checked, offline: list its scripts and plan the provisioning of a replication from the catalog cache. Each reads the draft in this process with Sync's own readers, opens no secret store
/// and no connection, and leaves the draft untouched. Neither runs a script: the test of one runs in the test host, in the server's sandbox (Design: docs/authoring-metadata.md#a-scripts-test-runs-in-the-workspaces-sandbox).
/// </summary>
public interface ISyncDraftTools
{
    Task<DraftToolResult> ScriptsAsync(string root, CancellationToken cancellationToken);

    /// <summary>The plan of a replication's source and target tables from the draft's <c>catalog-cache.yaml</c>, offline.</summary>
    Task<DraftToolResult> ProvisioningPlanAsync(string root, string replication, IReadOnlyDictionary<string, CachedProvisioningPlan.SourceSettings>? sources, CancellationToken cancellationToken);
}

public sealed partial class SyncProjectKind : ISyncDraftTools
{
    /// <summary>The answers' JSON: the names a screen reads (<c>command_text</c>, <c>source_plan</c>), and enums as words.</summary>
    private static readonly JsonSerializerOptions AnswerJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseLower, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.NonBacktracking)]
    private static partial Regex NamePattern();

    /// <summary>Whether <paramref name="name"/> can be the name of a script or a replication: it names a file under <c>config/</c>, so it can never start with <c>-</c>, hold a separator or leave the project.</summary>
    public static bool IsName(string? name) => name is not null && NamePattern().IsMatch(name) && !name.Contains("..", StringComparison.Ordinal);

    /// <summary>The draft's configuration, read only, with a secret store that holds and resolves nothing.</summary>
    private static ConfigRepository Repository(string root) => ConfigRepository.ReadOnly(Path.Combine(root, "config"), new SecretStore([], null));

    /// <summary>An answer whose words name the draft's folder as <c>.</c>: where the server keeps a draft is no business of a screen.</summary>
    private static DraftToolResult Answer(string root, object value)
    {
        var text = JsonSerializer.Serialize(value, AnswerJson);
        var full = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return new(true, [], JsonNode.Parse(text.Replace(JsonEncodedText.Encode(full).ToString(), ".", StringComparison.Ordinal)));
    }

    private static DraftToolResult Refused(string root, string message) =>
        new(false, [new("error", "DBD-WS-SYNC", message.Replace(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), ".", StringComparison.Ordinal))], null);

    public Task<DraftToolResult> ScriptsAsync(string root, CancellationToken cancellationToken) =>
        Task.FromResult(Answer(root, new { scripts = ScriptList.Of(Repository(root)) }));

    public Task<DraftToolResult> ProvisioningPlanAsync(string root, string replication, IReadOnlyDictionary<string, CachedProvisioningPlan.SourceSettings>? sources, CancellationToken cancellationToken)
    {
        var path = Path.Combine(root, CatalogCache.FileName);
        if (!File.Exists(path)) return Task.FromResult(Refused(root, $"{CatalogCache.FileName} is not in the draft: refresh the catalog cache of the project first (the Catalog tab of the workspace)."));
        var load = CatalogCache.Load(File.ReadAllText(path), CatalogCache.FileName);
        if (!load.Ok)
            return Task.FromResult(new DraftToolResult(false, [.. load.Diagnostics.Select(d => new ProjectDiagnostic("error", "DBD-WS-SYNC", $"{d.Code}: {d.Message}", CatalogCache.FileName, d.Line))], null));
        var repository = Repository(root);
        ReplicationTaskConfig task;
        try { task = repository.LoadReplicationTask(replication); }
        catch (FileNotFoundException) { return Task.FromResult(Refused(root, $"The replication '{replication}' does not exist in the draft.")); }
        catch (Exception ex) when (ex is ConfigValidationException or InvalidDataException or FormatException or YamlDotNet.Core.YamlException)
        {
            return Task.FromResult(Refused(root, $"config/replications/{replication}/task.yaml: {ex.Message}"));
        }
        return Task.FromResult(Answer(root, CachedProvisioningPlan.Plan(repository, task, load.Cache!, sources)));
    }
}
