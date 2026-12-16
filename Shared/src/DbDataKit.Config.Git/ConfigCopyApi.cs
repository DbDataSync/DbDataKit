using System.Text.Json;
using System.Text.Json.Nodes;

namespace DbDataKit.Config.Git;

/// <summary>
/// The two calls a server answers about its local copy (<see cref="LocalConfigCopy"/>), the same on every server whatever its web stack:
/// <list type="bullet">
/// <item><c>GET /api/v1/config/copy</c>: what the copy holds (<c>held</c>: <c>commit</c>, <c>digest</c>, <c>received_at</c>, <c>from</c>), the digest of the files on
/// disk now (<c>local_digest</c>), the changes made on the server since with their author (<c>changes</c>), the files changed by hand (<c>unrecorded</c>), and the
/// text of every changed file (<c>files</c>, null for a file removed).</item>
/// <item><c>PUT /api/v1/config/copy</c> with <c>{"commit", "digest", "basis", "from", "files": {"path": "text"}}</c>: the console's part, put in place
/// (<see cref="LocalConfigCopy.Apply"/>); the answer is the same as the read's.</item>
/// </list>
/// Both are an administrator's: a server's files are its whole configuration, with secret references and never a value. The caller checks the role and
/// records the audit; this class reads and writes the copy.
/// Design: docs/configuration.md#the-central-repository-and-the-local-copies
/// </summary>
public static class ConfigCopyApi
{
    /// <summary>The route of both calls on every server.</summary>
    public const string Route = "/api/v1/config/copy";

    /// <summary>The verb a server's audit records a part it took under.</summary>
    public const string ApplyVerb = "config.copy.apply";

    /// <summary>The body of the read: what the copy holds and what changed on the server since.</summary>
    public static JsonObject Read(LocalConfigCopy copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        var status = copy.Status();
        return new JsonObject
        {
            ["format"] = $"{LocalConfigCopy.Format}/{LocalConfigCopy.Version}",
            ["roots"] = new JsonArray([.. copy.Roots.Select(r => (JsonNode)r)]),
            ["held"] = HeldJson(status.Held),
            ["local_digest"] = status.LocalDigest,
            ["changes"] = new JsonArray([.. status.Changes.Select(c => (JsonNode)new JsonObject
            {
                ["id"] = c.Id, ["message"] = c.Message, ["author"] = new JsonObject { ["name"] = c.AuthorName, ["email"] = c.AuthorEmail }, ["at"] = c.At,
                ["paths"] = new JsonArray([.. c.Paths.Select(p => (JsonNode)p)]),
            })]),
            ["unrecorded"] = new JsonArray([.. status.Unrecorded.Select(p => (JsonNode)p)]),
            ["files"] = new JsonObject(status.Changed.Select(f => KeyValuePair.Create(f.Key, (JsonNode?)f.Value))),
        };
    }

    /// <summary>The <c>held</c> part of an answer: null before the console first sent anything.</summary>
    public static JsonObject? HeldJson(ConfigCopyHeld? held) => held is null ? null : new JsonObject
    {
        ["commit"] = held.Commit, ["digest"] = held.Digest, ["received_at"] = held.ReceivedAt, ["from"] = held.From,
    };

    /// <summary>
    /// Handles one call on <see cref="Route"/>: the status and the JSON body to answer. <paramref name="check"/> is the server's own reading of the files it
    /// is sent; <paramref name="applied"/> runs after a part is in place (to reload what the server runs from).
    /// </summary>
    public static (int Status, JsonObject Body) Handle(LocalConfigCopy copy, string method, string? body, Func<IReadOnlyDictionary<string, string>, string?>? check = null, Action<ConfigCopyHeld>? applied = null)
    {
        ArgumentNullException.ThrowIfNull(copy);
        try
        {
            switch (method)
            {
                case "GET":
                    return (200, Read(copy));
                case "PUT":
                    var sent = Parse(body);
                    var held = copy.Apply(sent.Commit, sent.Digest, sent.Basis, sent.Files, sent.From, check);
                    applied?.Invoke(held);
                    return (200, Read(copy));
                default:
                    return (405, Error("This call is GET or PUT."));
            }
        }
        catch (ConfigCopyException ex) { return (ex.Status, Error(ex.Message)); }
    }

    /// <summary>An answer that says why, in words.</summary>
    public static JsonObject Error(string message) => new() { ["error"] = message };

    private sealed record Sent(string Commit, string Digest, string Basis, string? From, IReadOnlyDictionary<string, string> Files);

    private static Sent Parse(string? body)
    {
        JsonObject json;
        try { json = JsonNode.Parse(body ?? "") as JsonObject ?? throw new ConfigCopyException(400, "The body is a JSON object."); }
        catch (JsonException ex) { throw new ConfigCopyException(400, "The body is not JSON.", ex); }
        string Text(string key) => json[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : throw new ConfigCopyException(400, $"The body has no '{key}'.");
        if (json["files"] is not JsonObject files) throw new ConfigCopyException(400, "The body has no 'files' object.");
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, value) in files)
            texts[path] = value is JsonValue v && v.TryGetValue<string>(out var s) ? s : throw new ConfigCopyException(400, $"The file '{path}' is not text.");
        return new Sent(Text("commit"), Text("digest"), Text("basis"), json["from"] is JsonValue f && f.TryGetValue<string>(out var from) ? from : null, texts);
    }
}
