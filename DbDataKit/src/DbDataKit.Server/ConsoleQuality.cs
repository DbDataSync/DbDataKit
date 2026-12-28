using System.Text.Json.Nodes;

namespace DbDataKit.Server;

/// <summary>What one server said about its checks when it was asked: its overview as it sent it, or why it gave none.</summary>
public sealed record ServerQualityAnswer(string Server, string InstanceId, string? Product, JsonObject? Overview, string? Error);

/// <summary>
/// The suite's data quality as the console sees it (plan 23a FQ17): each server that keeps check results is asked for them through the relay, as the signed-in person, and the answers are joined by dataset identity, so a table one
/// server writes and another reads is one dataset with the checks of both. The Runner keeps them (plan 35 I3): a task that loads a dataset evaluates its checks and the Runner records the results in its group's <c>quality</c> module and
/// answers <c>/api/v1/quality</c>. A server that does not answer is named and left out; the others still show. A background pass (the alert watcher) reads
/// as the console itself (<see cref="ConsoleRelay.ReadAsConsoleAsync"/>), since nobody is signed in to read as. The history of one check and the release of
/// a block are the server's own calls (<c>/relay/{server}/api/v1/quality/...</c>): the console holds no results and decides no block.
/// </summary>
public sealed class ConsoleQuality(ConsoleInstances instances, ConsoleRelay relay)
{
    /// <summary>The path of a product's check results on its management API, or null for a product that keeps none: the Runner keeps them (plan 35 I3), a Gateway and a Workspace server do not.</summary>
    public static string? PathOf(string? product) => product == ServerProducts.Runner ? "/api/v1/quality" : null;

    /// <summary>The latest result of every check in an overview as the lineage graph reads it (plan 23a FQ16): one <see cref="DbDataKit.Lineage.NodeCheck"/> per check and server.</summary>
    public static IReadOnlyList<DbDataKit.Lineage.NodeCheck> ChecksOf(JsonObject overview)
    {
        var all = new List<DbDataKit.Lineage.NodeCheck>();
        foreach (var dataset in overview["datasets"]?.AsArray() ?? [])
            foreach (var check in dataset?["checks"]?.AsArray() ?? [])
                if (dataset?["dataset"]?.GetValue<string>() is { } identity && check?["check_id"]?.GetValue<string>() is { } id && check["status"]?.GetValue<string>() is { } status)
                    all.Add(new DbDataKit.Lineage.NodeCheck(identity, id, status, check["blocking"]?.GetValue<bool>() ?? false, check["blocked_since"]?.GetValue<DateTimeOffset>()));
        return all;
    }

    /// <summary>The sample keys of a check's latest failed result as its server keeps them (the history route), for an alert; empty when the server does not answer or has none.</summary>
    public async Task<IReadOnlyList<string>> SampleKeysAsync(string serverId, string? product, string dataset, string checkId, CancellationToken ct, bool asConsole = false)
    {
        if (instances.Registry.Find(serverId) is not { } instance || PathOf(product) is not { } path) return [];
        var (code, body) = await ReadAsync(instance, $"{path}/history?dataset={Uri.EscapeDataString(dataset)}&check={Uri.EscapeDataString(checkId)}", asConsole, ct);
        if (code != 200 || body?["results"]?.AsArray() is not { } results) return [];
        var latest = results.FirstOrDefault(r => r?["status"]?.GetValue<string>() == "fail");
        return [.. (latest?["sample_keys"]?.AsArray() ?? []).Select(k => k?.GetValue<string>()).Where(k => k is not null).Select(k => k!)];
    }

    /// <summary>The overview of every server's checks, read as the signed-in person, or as the console itself when <paramref name="asConsole"/> (a background pass).</summary>
    public async Task<JsonObject> OverviewAsync(CancellationToken ct, bool asConsole = false)
    {
        var statuses = await instances.StatusOfAllAsync(ct);
        var answers = (await Task.WhenAll(statuses.Select(s => AnswerAsync(s, asConsole, ct)))).Where(a => a is not null).Select(a => a!).OrderBy(a => a.Server, StringComparer.Ordinal).ToList();

        var datasets = new SortedDictionary<string, List<JsonObject>>(StringComparer.Ordinal);
        foreach (var answer in answers.Where(a => a.Overview is not null))
            foreach (var dataset in answer.Overview!["datasets"]?.AsArray() ?? [])
                foreach (var check in dataset!["checks"]!.AsArray())
                {
                    var copy = (JsonObject)check!.DeepClone();
                    copy["server"] = answer.Server;
                    copy["server_id"] = answer.InstanceId;
                    copy["product"] = answer.Product;
                    var identity = (string)dataset["dataset"]!;
                    if (!datasets.TryGetValue(identity, out var list)) datasets[identity] = list = [];
                    list.Add(copy);
                }

        return new JsonObject
        {
            ["datasets"] = new JsonArray(datasets.Select(d => (JsonNode)new JsonObject
            {
                ["dataset"] = d.Key,
                ["blocking"] = d.Value.Count(c => (bool)c["blocking"]!),
                ["checks"] = new JsonArray(d.Value.OrderBy(c => (string)c["check_id"]!, StringComparer.Ordinal).ThenBy(c => (string)c["server"]!, StringComparer.Ordinal).Select(c => (JsonNode)c).ToArray()),
            }).ToArray()),
            ["servers"] = new JsonArray(answers.Select(a => (JsonNode)new JsonObject
            {
                ["server"] = a.Server, ["server_id"] = a.InstanceId, ["product"] = a.Product, ["error"] = a.Error,
                ["checks"] = a.Overview?["datasets"]?.AsArray().Sum(d => d!["checks"]!.AsArray().Count),
                ["can_run"] = a.Overview is not null && (bool?)a.Overview["can_run"] == true, ["run_note"] = (string?)a.Overview?["run_note"], ["can_release"] = a.Overview is not null && (bool?)a.Overview["can_release"] == true,
            }).ToArray()),
        };
    }

    private Task<(int Status, JsonNode? Body)> ReadAsync(DbDataKit.Web.Trust.RegisteredInstance instance, string path, bool asConsole, CancellationToken ct) =>
        asConsole ? relay.ReadAsConsoleAsync(instance, path, ct) : relay.CallAsync(instance, HttpMethod.Get, path, null, ct);

    private async Task<ServerQualityAnswer?> AnswerAsync(InstanceStatus status, bool asConsole, CancellationToken ct)
    {
        var instance = status.Instance;
        if (!status.Reachable) return new(instance.Name, instance.InstanceId, status.Product, null, status.Problem ?? "It did not answer.");
        if (PathOf(status.Product) is not { } path) return null;                      // a Gateway or a Workspace server keeps no check results: not part of this
        var (code, body) = await ReadAsync(instance, path, asConsole, ct);
        if (code != 200 || body is not JsonObject overview) return new(instance.Name, instance.InstanceId, status.Product, null, (body as JsonObject)?["error"]?.GetValue<string>() ?? $"It answered {code}.");
        return new(instance.Name, instance.InstanceId, status.Product, overview, null);
    }
}
