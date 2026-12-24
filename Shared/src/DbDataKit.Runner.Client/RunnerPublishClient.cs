using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Config.Yaml;
using DbDataKit.Runner;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataKit.Runner.Client;

/// <summary>Signs a version of a package as it is published: its name, its manifest's text and its files (path, SHA-256, size); null publishes it unsigned. A refusal to sign is a <see cref="RunnerClientException"/>.</summary>
public delegate Task<string?> PackageSigner(string package, string manifest, IReadOnlyList<ArtifactRef> files, string? build, CancellationToken ct);

/// <summary>A call to a runner failed or was refused; the message is the server's own, or says what could not be done here.</summary>
public sealed class RunnerClientException(string message, Exception? inner = null) : InvalidOperationException(message, inner);

/// <summary>What <see cref="RunnerPublishClient.PublishAsync"/> did: the version the runner has now, and how many files it sent and how many it already had.</summary>
public sealed record ClientPublished(string Package, string Channel, int Version, bool Changed, string Mode, string Signature, int Uploaded, int Skipped, IReadOnlyList<string> Tasks);

/// <summary>
/// One file of a package to publish: its path under the package's <c>files/</c>, its SHA-256 (lower-case hex) and size, and how to read it. <see cref="Open"/> is called only when the runner does not
/// hold the file yet, so a file read from elsewhere (a Workspace's build) is fetched only when it is sent.
/// </summary>
public sealed record PackageUpload(string Path, string Sha256, long Size, Func<CancellationToken, Task<Stream>> Open)
{
    /// <summary>The files under <paramref name="directory"/> but <paramref name="except"/>, with their hashes, each read from disk when it is sent.</summary>
    public static async Task<IReadOnlyList<PackageUpload>> FromDirectoryAsync(string directory, string? except, CancellationToken ct)
    {
        var skip = except is null ? null : System.IO.Path.GetFullPath(except);
        var files = new List<PackageUpload>();
        foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            if (System.IO.Path.GetFullPath(path) == skip) continue;
            await using var stream = File.OpenRead(path);
            var file = path;
            files.Add(new PackageUpload(System.IO.Path.GetRelativePath(directory, path).Replace(System.IO.Path.DirectorySeparatorChar, '/'), Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct)), stream.Length,
                _ => Task.FromResult<Stream>(File.OpenRead(file))));
        }

        return files;
    }
}

/// <summary>What <see cref="RunnerPublishClient.PromoteAsync"/> did: the version <see cref="To"/> serves now and the state the runner answered with (<c>activated</c>, or <c>waitingforruns</c> while runs of the package in flight finish).</summary>
public sealed record ClientPromoted(string Package, string From, string To, int Version, string State, string Message);

/// <summary>A task's scheduling state as a runner reports it (plan 28c E09): who schedules it, since when and why, its position and pause, the items of it running and waiting, and the version its channel serves (null: no projection has it yet).</summary>
public sealed record ClientTaskSchedule(string Task, string Owner, string? OwnerSetBy, DateTimeOffset? OwnerSetAt, string? Reason, DateTimeOffset? HandledUpTo, bool Paused, string? PausedBy, DateTimeOffset? PausedAt, int Running, int Queued, string? Version);

/// <summary>The position a product's scheduler hands to the runner with a task: scheduled times up to <paramref name="HandledUpTo"/> are dealt with, and its pause if it had one.</summary>
public sealed record ClientSeed(DateTimeOffset HandledUpTo, string? PausedBy, DateTimeOffset? PausedAt);

/// <summary>One item of a task's checkpoint as the runner has it (plan 28c E12c): its key, its version and its parts as text (times as ISO 8601 in UTC).</summary>
/// <summary>A part value to write into a checkpoint item by hand: <see cref="Type"/> is <c>text</c>, <c>time</c> (ISO 8601), <c>int</c> or <c>bool</c>.</summary>
public sealed record ClientPartValue(string Type, string Value);

public sealed record ClientCheckpointItem(string Key, long Version, IReadOnlyDictionary<string, string> Parts);

/// <summary>How a task's last run on the runner ended, as the runner's status gives it (plan 28c E10).</summary>
public sealed record ClientLastRun(string Id, string Outcome, DateTimeOffset Started, DateTimeOffset? Finished, int Attempt, long? Rows);

/// <summary>A task as the runner's status lists it: who schedules it, the next time it is due, its last run, what is running or waiting there and whether it is paused (plan 28c E10).</summary>
public sealed record ClientTaskStatus(string Task, string Owner, DateTimeOffset? NextDue, ClientLastRun? LastRun, int Running, int Queued, bool Paused, string? PausedBy);

/// <summary>A run of a task as the runner lists it (plan 28c E13): its id, task, attempt, outcome (lower case), times, the rows it moved, the item it failed on and how it failed (kind and message).</summary>
public sealed record ClientRun(Guid Id, string Task, int Attempt, string Outcome, DateTimeOffset Started, DateTimeOffset? Finished, long? Rows, string? FailedItem, string? FailureKind, string? FailureMessage, string? PackageVersion)
{
    internal static ClientRun From(JsonNode r) => new(Guid.Parse((string)r["id"]!), (string)r["task"]!, (int?)r["attempt"] ?? 1, (string)r["outcome"]!, RunnerPublishClient.Time(r["started"])!.Value, RunnerPublishClient.Time(r["finished"]), (long?)r["rows"], (string?)r["failed_item"],
        (string?)r["failure"]?["kind"], (string?)r["failure"]?["message"], (string?)r["package_version"]);
}

/// <summary>One line of a run's log as the runner holds it.</summary>
public sealed record ClientLogLine(long Id, DateTimeOffset At, string Level, string? Item, string Message);

/// <summary>A completed step of a task's run: its key, when it started and completed, its result as JSON text (null for a step that has none) and, for a streamed result, the payload <c>StepPayloadAsync</c> reads.</summary>
public sealed record ClientStep(string Key, DateTimeOffset Started, DateTimeOffset? Completed, string? Result, Guid? Payload = null);

/// <summary>One scheduling decision of an observed task: <paramref name="Source"/> is <c>runner</c> (would have queued) or <c>old</c> (the product queued).</summary>
public sealed record ClientDecision(string Source, DateTimeOffset At, int Missed, bool Paused);

/// <summary>
/// Calls a runner's management API through a link that carries each call and says who makes it (<see cref="IDefinitionsLink"/>, paths relative to
/// <c>/api/v1/</c>): the console's control service calls as the signed-in person with its own suite certificate. Publishing asks
/// <c>HEAD /api/v1/artifacts/{sha256}</c> for every file and uploads only those the runner does not have, then publishes the version in one call
/// (<c>PUT /api/v1/definitions/integration/{name}</c>).
/// </summary>
public sealed class RunnerPublishClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IDefinitionsLink givenLink;

    private RunnerPublishClient(IDefinitionsLink link) => givenLink = link;

    /// <summary>A client for one runner reached through <paramref name="link"/>.</summary>
    public static RunnerPublishClient ForLink(IDefinitionsLink link) => new(link);

    /// <summary>
    /// Publishes the package of <paramref name="manifestPath"/> with the files of <paramref name="directory"/> in <paramref name="channel"/> (staged, or served): files the runner holds are not sent again. <paramref name="build"/>, when given,
    /// is the record of the build the package is deployed from, which the runner keeps with the version; <paramref name="sign"/>, when given, is asked for the version's signature once the files are on the runner (the package's name,
    /// the manifest and the files) and answers null to publish it unsigned; what it signs covers <paramref name="build"/>. <paramref name="hold"/>, with <paramref name="stage"/>, asks the runner to keep the staged version from activating by
    /// itself until an administrator activates it (<see cref="ActivateAsync"/>); the text says what it waits for.
    /// </summary>
    public async Task<ClientPublished> PublishAsync(string manifestPath, string directory, string channel, bool stage, int? expectedVersion, Action<string>? log = null, CancellationToken ct = default, string? note = null,
        PackageSigner? sign = null, string? build = null, string? hold = null)
    {
        Check(manifestPath, stage, hold);
        if (!Directory.Exists(directory)) throw new RunnerClientException($"The package directory '{directory}' does not exist.");
        return await PublishAsync(manifestPath, await PackageUpload.FromDirectoryAsync(directory, manifestPath, ct), channel, stage, expectedVersion, log, ct, note, sign, build, hold);
    }

    /// <summary>
    /// Publishes the package of <paramref name="manifestPath"/> with <paramref name="files"/>, as the directory form does: each file the runner does not hold is opened and sent, and a file it holds is
    /// neither opened nor sent.
    /// </summary>
    public async Task<ClientPublished> PublishAsync(string manifestPath, IReadOnlyList<PackageUpload> files, string channel, bool stage, int? expectedVersion, Action<string>? log = null, CancellationToken ct = default, string? note = null,
        PackageSigner? sign = null, string? build = null, string? hold = null)
    {
        Check(manifestPath, stage, hold);
        var text = File.ReadAllText(manifestPath);
        var load = PackageManifestReader.Load(text, manifestPath);
        if (!load.Ok) throw new RunnerClientException(string.Join(Environment.NewLine, load.Diagnostics.Where(d => d.Severity == ConfigSeverity.Error).Select(d => d.ToString())));
        var manifest = load.Manifest!;

        var link = await OpenAsync(log, ct);
        using var _ = link;
        Task<HttpResponseMessage> Send(HttpMethod method, string path, HttpContent? content = null) => link.SendAsync(method, path, content, ct);
        Task<RunnerClientException> Refused(HttpResponseMessage response, string doing) => link.RefusedAsync(response, doing, ct);

        int uploaded = 0, skipped = 0;
        var done = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (!done.Add(file.Sha256)) { skipped++; continue; }
            using (var head = await Send(HttpMethod.Head, $"api/v1/artifacts/{file.Sha256}"))
            {
                if (head.StatusCode == HttpStatusCode.OK) { skipped++; continue; }
                if (head.StatusCode != HttpStatusCode.NotFound) throw await Refused(head, $"to say whether it has {file.Path}");
            }

            await using var stream = await file.Open(ct);
            using var content = new StreamContent(stream);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            content.Headers.ContentLength = file.Size;
            using var put = await Send(HttpMethod.Put, $"api/v1/artifacts/{file.Sha256}", content);
            if (!put.IsSuccessStatusCode) throw await Refused(put, $"the file {file.Path}");
            uploaded++;
            log?.Invoke($"Uploaded {file.Path} ({file.Size} bytes).");
        }

        var body = new JsonObject
        {
            ["manifest"] = text,
            ["channel"] = channel,
            ["mode"] = stage ? "stage" : "serve",
            ["artifacts"] = new JsonArray([.. files.Select(f => (JsonNode)new JsonObject { ["path"] = f.Path, ["sha256"] = f.Sha256, ["size"] = f.Size })]),
        };
        if (expectedVersion is { } expected) body["expected_version"] = expected;
        if (build is not null) body["build"] = build;
        if (hold is not null) body["hold"] = hold;
        if (sign is not null && await sign(manifest.PackageName, text, [.. files.Select(f => new ArtifactRef(f.Path, f.Sha256, f.Size, null))], build, ct) is { } signature) body["signature"] = signature;
        // where the version came from, kept with it on the runner (a Workspace names its project, so the Runner's screens link back to it, plan 33 SC22l)
        if (!string.IsNullOrWhiteSpace(note)) body["note"] = note;
        using var publish = await Send(HttpMethod.Put, $"api/v1/definitions/integration/{Uri.EscapeDataString(manifest.PackageName)}", JsonContent.Create(body, options: Json));
        if (!publish.IsSuccessStatusCode) throw await Refused(publish, $"the package {manifest.PackageName}");
        var answer = JsonNode.Parse(await publish.Content.ReadAsStringAsync(ct))!;
        return new ClientPublished(manifest.PackageName, channel, (int)answer["version"]!, (bool)answer["changed"]!, (string)answer["mode"]!, (string)answer["signature"]!, uploaded, skipped,
            [.. answer["tasks"]!.AsArray().Select(t => (string)t!)]);
    }

    private static void Check(string manifestPath, bool stage, string? hold)
    {
        if (hold is not null && !stage) throw new RunnerClientException("A hold is asked of a staged version; a version served at once has nothing to wait for.");
        if (!File.Exists(manifestPath)) throw new RunnerClientException($"The manifest '{manifestPath}' does not exist.");
    }

#pragma warning disable IDE0060 // the log is kept for the calls that report their steps
    private Task<Link> OpenAsync(Action<string>? log, CancellationToken ct) => Task.FromResult(new Link(givenLink));
#pragma warning restore IDE0060

    private sealed class Link(IDefinitionsLink through) : IDisposable
    {
        /// <summary>The name the runner is known by: the link's.</summary>
        public string Name => through.Name;

        public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken ct)
        {
            const string prefix = "api/v1/";
            try { return await through.SendAsync(method, path.StartsWith(prefix, StringComparison.Ordinal) ? path[prefix.Length..] : path, content, ct); }
            catch (HttpRequestException ex) { throw new RunnerClientException($"{through.Name} could not be reached ({ex.Message}).", ex); }
        }

        public async Task<RunnerClientException> RefusedAsync(HttpResponseMessage response, string doing, CancellationToken ct)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            string? error = null;
            try { error = JsonNode.Parse(body)?["error"]?.GetValue<string>(); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { /* not our JSON */ }
            return new RunnerClientException($"The runner refused {doing} ({(int)response.StatusCode}): {error ?? (body.Length > 0 ? body : response.ReasonPhrase)}");
        }

        public void Dispose() { }
    }

    /// <summary>
    /// Binds the connection slots of <paramref name="package"/> in <paramref name="channel"/> (slot name to the name of what it is bound to, never a value): <c>PUT /api/v1/bindings/{channel}/integration/{name}</c>. A channel's slots are
    /// its own, so promoting a version to another channel binds that channel's connections here. <paramref name="expectedRevision"/> is the binding revision the caller saw (null does not check).
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>> BindAsync(string package, string channel, IReadOnlyDictionary<string, string> slots, int? expectedRevision = null, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        var body = new JsonObject { ["slots"] = new JsonObject([.. slots.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => KeyValuePair.Create(s.Key, (JsonNode?)JsonValue.Create(s.Value)))]) };
        if (expectedRevision is { } revision) body["expected_revision"] = revision;
        using var response = await link.SendAsync(HttpMethod.Put, $"api/v1/bindings/{Uri.EscapeDataString(channel)}/integration/{Uri.EscapeDataString(package)}", JsonContent.Create(body, options: Json), ct);
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"the bindings of {package} on {channel}", ct);
        var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!;
        return answer["bindings"]!.AsArray().ToDictionary(b => (string)b!["slot"]!, b => (string)b!["bound_to"]!, StringComparer.Ordinal);
    }

    /// <summary>
    /// What the runner holds of <paramref name="package"/>: <c>GET /api/v1/definitions/integration/{name}</c> as the runner answers it (versions, what each channel serves and has staged, the staging progress, the slots the manifests declare, the
    /// bindings, what each instance reports and the latest events), or null when the runner has no such package. A viewer's call.
    /// </summary>
    public async Task<JsonNode?> DescribeAsync(string package, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        using var response = await link.SendAsync(HttpMethod.Get, $"api/v1/definitions/integration/{Uri.EscapeDataString(package)}", null, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"to describe {package}", ct);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
    }

    /// <summary>
    /// Activates the version staged in <paramref name="channel"/> (<c>POST /api/v1/definitions/integration/{name}/activate</c>), an administrator's call on the runner: a version staged with a hold waits for it. <paramref name="reason"/> is kept
    /// in the runner's record of the activation. The answer is the version now active, or null while the activation waits for runs in flight (the runner tries again).
    /// </summary>
    public async Task<int?> ActivateAsync(string package, string channel, string? reason, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        var body = new JsonObject { ["channel"] = channel };
        if (!string.IsNullOrWhiteSpace(reason)) body["reason"] = reason;
        using var response = await link.SendAsync(HttpMethod.Post, $"api/v1/definitions/integration/{Uri.EscapeDataString(package)}/activate", JsonContent.Create(body, options: Json), ct);
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"to activate {package} in {channel}", ct);
        var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
        return response.StatusCode == HttpStatusCode.Accepted ? null : answer?["active"] is JsonValue v && v.TryGetValue<int>(out var active) ? active : answer?["version"] is JsonValue w && w.TryGetValue<int>(out var version) ? version : null;
    }

    /// <summary>
    /// Promotes the version <paramref name="from"/> serves to <paramref name="to"/> (plan 21, plan 30): the same stored version, not a copy, by <c>POST /api/v1/definitions/integration/{name}/switch</c>, which is an administrator's call
    /// on the runner (a pairing whose roles do not include it is refused with the runner's own words). The connection slots of <paramref name="to"/> are its own: bind them first (<see cref="BindAsync"/>), or the runner refuses naming the slot and the channel.
    /// </summary>
    public async Task<ClientPromoted> PromoteAsync(string package, string from, string to, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        int version;
        using (var described = await link.SendAsync(HttpMethod.Get, $"api/v1/definitions/integration/{Uri.EscapeDataString(package)}", null, ct))
        {
            if (described.StatusCode == HttpStatusCode.NotFound) throw new RunnerClientException($"The runner has no package '{package}': publish it to '{from}' first.");
            if (!described.IsSuccessStatusCode) throw await link.RefusedAsync(described, $"to describe {package}", ct);
            var channels = JsonNode.Parse(await described.Content.ReadAsStringAsync(ct))!["channels"]!.AsArray();
            var head = channels.FirstOrDefault(c => (string?)c!["channel"] == from);
            version = head?["active"]?.GetValue<int>() ?? 0;
            if (version <= 0)
                throw new RunnerClientException($"The package '{package}' has no active version in channel '{from}' to promote{(head?["staged"] is not null ? $" (version {head["staged"]} is staged there, not active yet)" : "")}.");
        }

        var body = new JsonObject { ["channel"] = to, ["version"] = version };
        using var response = await link.SendAsync(HttpMethod.Post, $"api/v1/definitions/integration/{Uri.EscapeDataString(package)}/switch", JsonContent.Create(body, options: Json), ct);
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"to promote {package} version {version} from {from} to {to}", ct);
        var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!;
        return new ClientPromoted(package, from, to, version, (string?)answer["state"] ?? "unknown", (string?)answer["message"] ?? "");
    }

    // ---- who schedules a task (plan 28c E09); these need the Operator role of the pairing, except reading

    private static string TaskPath(string package, string channel, string task) => $"api/v1/tasks/{Uri.EscapeDataString(package)}/{Uri.EscapeDataString(channel)}/{Uri.EscapeDataString(task)}";

    internal static DateTimeOffset? Time(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var text) ? DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal) : null;

    /// <summary>Who schedules the task on the runner, its position and pause, and whether anything of it is running or waiting there: <c>GET .../tasks/{package}/{channel}/{task}/schedule</c>.</summary>
    public async Task<ClientTaskSchedule> ScheduleOfAsync(string package, string channel, string task, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        using var response = await link.SendAsync(HttpMethod.Get, TaskPath(package, channel, task) + "/schedule", null, ct);
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"to say who schedules {package}/{channel}/{task}", ct);
        var a = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!;
        return new ClientTaskSchedule((string)a["task"]!, (string)a["owner"]!, (string?)a["owner_set_by"], Time(a["owner_set_at"]), (string?)a["reason"], Time(a["handled_up_to"]), (bool)a["paused"]!, (string?)a["paused_by"], Time(a["paused_at"]),
            (int)a["running"]!, (int)a["queued"]!, (string?)a["version"]);
    }

    /// <summary>Sets who schedules the task on the runner (<c>old</c>, <c>observe</c> or <c>runner</c>) with the position the product's scheduler had reached: <c>PUT .../owner</c>, audited by the runner with the caller as the actor.</summary>
    public async Task SetOwnerAsync(string package, string channel, string task, string owner, string? reason, ClientSeed? seed, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        var body = new JsonObject { ["owner"] = owner };
        if (reason is not null) body["reason"] = reason;
        if (seed is not null)
        {
            body["handled_up_to"] = seed.HandledUpTo.UtcDateTime.ToString("O");
            if (seed.PausedBy is not null) body["paused_by"] = seed.PausedBy;
            if (seed.PausedAt is { } at) body["paused_at"] = at.UtcDateTime.ToString("O");
        }

        using var response = await link.SendAsync(HttpMethod.Put, TaskPath(package, channel, task) + "/owner", JsonContent.Create(body, options: Json), ct);
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"to make {owner} the owner of {package}/{channel}/{task}", ct);
    }

    /// <summary>The decisions the runner recorded for an observed task, its own and the product's, oldest first: <c>GET .../decisions</c>.</summary>
    public async Task<IReadOnlyList<ClientDecision>> DecisionsAsync(string package, string channel, string task, DateTimeOffset? since = null, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        using var response = await link.SendAsync(HttpMethod.Get, TaskPath(package, channel, task) + "/decisions" + (since is { } from ? "?since=" + Uri.EscapeDataString(from.UtcDateTime.ToString("O")) : ""), null, ct);
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"for the decisions of {package}/{channel}/{task}", ct);
        var a = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!;
        return [.. a["decisions"]!.AsArray().Select(d => new ClientDecision((string)d!["source"]!, Time(d["at"])!.Value, (int)d["missed"]!, (bool)d["paused"]!))];
    }

    /// <summary>Tells the runner that the product's own scheduler queued a run of an observed task at <paramref name="at"/>, to be compared with what the runner would have done: <c>POST .../decisions</c>.</summary>
    public async Task ReportDecisionAsync(string package, string channel, string task, DateTimeOffset at, int missed, bool paused, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        var body = new JsonObject { ["at"] = at.UtcDateTime.ToString("O"), ["missed"] = missed, ["paused"] = paused };
        using var response = await link.SendAsync(HttpMethod.Post, TaskPath(package, channel, task) + "/decisions", JsonContent.Create(body, options: Json), ct);
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"the decision for {package}/{channel}/{task}", ct);
    }

    /// <summary>Stops the task being queued at its scheduled times until it is resumed: <c>POST .../pause</c> (an operator of the pairing; the runner audits the paired client as the actor).</summary>
    public async Task PauseAsync(string package, string channel, string task, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        using var response = await link.SendAsync(HttpMethod.Post, TaskPath(package, channel, task) + "/pause", null, ct);
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"to pause {package}/{channel}/{task}", ct);
    }

    /// <summary>Lets a paused task be queued again at its scheduled times: <c>POST .../resume</c>.</summary>
    public async Task ResumeAsync(string package, string channel, string task, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        using var response = await link.SendAsync(HttpMethod.Post, TaskPath(package, channel, task) + "/resume", null, ct);
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"to resume {package}/{channel}/{task}", ct);
    }

    /// <summary>Queues a run of the task now, apart from its schedule: <c>POST .../run</c>. The id of the run, or null when one is queued or running already (409).</summary>
    public async Task<string?> RunNowAsync(string package, string channel, string task, Action<string>? log = null, CancellationToken ct = default) =>
        await RunNowAsync(package, channel, task, inputs: null, log, ct);

    /// <summary>Queues a run of the task now with <paramref name="inputs"/> (names and text values, as the manifest declares them; the body is <c>{"inputs": {...}}</c>).</summary>
    public async Task<string?> RunNowAsync(string package, string channel, string task, IReadOnlyDictionary<string, string>? inputs, Action<string>? log = null, CancellationToken ct = default) =>
        await RunNowAsync(package, channel, task, inputs, onBehalfOf: null, log, ct);

    /// <summary>
    /// Queues a run of the task now for a person the caller signed in (<paramref name="onBehalfOf"/>, such as "Ada via Main console"): the run's record names the person with this client beside them, and a task that writes under a
    /// person's name (Build's apply, acknowledge and seed) writes theirs (plan 28c E21).
    /// </summary>
    public Task<string?> RunNowAsync(string package, string channel, string task, IReadOnlyDictionary<string, string>? inputs, string? onBehalfOf, Action<string>? log = null, CancellationToken ct = default) =>
        QueueRunAsync(package, channel, task, null, inputs, onBehalfOf, log, ct);

    /// <summary>
    /// Queues a run of a manual-only task of <paramref name="version"/>, a version the runner holds but need not serve, such as a staged one (plan 28c E21, step e: a draft's database setup applied before it is published). Null when a
    /// run of the task is queued or running already; a version or task the runner does not have, or a task with a schedule, is a refusal naming it.
    /// </summary>
    public Task<string?> RunVersionAsync(string package, string channel, string task, string version, IReadOnlyDictionary<string, string>? inputs, string? onBehalfOf, Action<string>? log = null, CancellationToken ct = default) =>
        QueueRunAsync(package, channel, task, version, inputs, onBehalfOf, log, ct);

    private async Task<string?> QueueRunAsync(string package, string channel, string task, string? version, IReadOnlyDictionary<string, string>? inputs, string? onBehalfOf, Action<string>? log, CancellationToken ct)
    {
        using var link = await OpenAsync(log, ct);
        var body = new JsonObject();
        if (!string.IsNullOrWhiteSpace(onBehalfOf)) body["on_behalf_of"] = onBehalfOf;
        if (version is not null) body["version"] = version;
        if (inputs is { Count: > 0 })
        {
            var map = new JsonObject();
            foreach (var (name, value) in inputs) map[name] = value;
            body["inputs"] = map;
        }

        using var response = await link.SendAsync(HttpMethod.Post, TaskPath(package, channel, task) + "/run", new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        if (response.StatusCode == HttpStatusCode.Conflict) return null;
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"to run {package}/{channel}/{task}", ct);
        return (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!["run_id"];
    }

    /// <summary>
    /// Stops one run of the runner by its id: <c>POST api/v1/runs/{id}/cancel</c> (an operator of the pairing; audited as <c>runner.run.cancel</c>). True when the run was cancelled or its loop was asked to stop; false when the runner has
    /// no such run (404) or it ended already (409).
    /// </summary>
    public async Task<bool> CancelRunAsync(Guid runId, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        using var response = await link.SendAsync(HttpMethod.Post, $"api/v1/runs/{runId}/cancel", null, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict) return false;
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"to cancel the run {runId}", ct);
        return true;
    }

    /// <summary>
    /// Changes parts of one item of a task's checkpoint by hand (<c>POST .../checkpoints/{name}/set</c>, operator; audited with before and after): the parts in <paramref name="set"/> are written and those in <paramref name="remove"/> dropped, only if the
    /// item is still at <paramref name="version"/> (the version a read gave; 0 for an item that does not exist yet). The new version, or null when a run moved the item meanwhile (409): read it again.
    /// </summary>
    public async Task<long?> SetCheckpointAsync(string package, string channel, string task, string name, string key, long version, IReadOnlyDictionary<string, ClientPartValue> set, IReadOnlyCollection<string> remove, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        var parts = new JsonObject();
        foreach (var (part, value) in set) parts[part] = new JsonObject { ["type"] = value.Type, ["value"] = value.Value };
        var body = new JsonObject { ["key"] = key, ["version"] = version, ["set"] = parts, ["remove"] = new JsonArray(remove.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray()) };
        using var response = await link.SendAsync(HttpMethod.Post, TaskPath(package, channel, task) + $"/checkpoints/{name}/set", new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        if (response.StatusCode == HttpStatusCode.Conflict) return null;
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"to change the checkpoint {name} of {package}/{channel}/{task}", ct);
        return (long?)JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!["version"];
    }

    /// <summary>Puts an item in the task's own queue (<c>POST .../work</c>, the operator role): the way to hand work to a run that is up already. The id of the item's run.</summary>
    public async Task<string> EnqueueWorkAsync(string package, string channel, string task, string kind, string subject, string part, string? payload, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        var body = new JsonObject { ["kind"] = kind, ["subject"] = subject, ["part"] = part, ["payload"] = payload };
        using var response = await link.SendAsync(HttpMethod.Post, TaskPath(package, channel, task) + "/work", new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"to queue work for {package}/{channel}/{task}", ct);
        return (string)JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!["run_id"]!;
    }

    /// <summary>The items of the task's checkpoint <paramref name="name"/> as the runner holds them now: <c>GET .../checkpoints/{name}</c> (the operator role).</summary>
    public async Task<IReadOnlyList<ClientCheckpointItem>> CheckpointAsync(string package, string channel, string task, string name, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        using var response = await link.SendAsync(HttpMethod.Get, TaskPath(package, channel, task) + "/checkpoints/" + Uri.EscapeDataString(name), null, ct);
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"to read the checkpoint {name} of {package}/{channel}/{task}", ct);
        var items = (JsonArray)JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!["items"]!;
        return [.. items.Select(i => new ClientCheckpointItem((string)i!["key"]!, (long)i["version"]!, ((JsonObject)i["parts"]!).ToDictionary(p => p.Key, p => p.Value?.ToString() ?? "")))];
    }

    /// <summary>The runs of a task, newest first (<c>GET /api/v1/runs</c>, the viewer role); <paramref name="before"/> pages by the start of the last run seen, <paramref name="outcome"/> narrows to one outcome (<c>running</c>, <c>failed</c>), a null <paramref name="task"/> reads every task of the package and channel.</summary>
    public async Task<IReadOnlyList<ClientRun>> RunsAsync(string package, string channel, string? task, int limit = 100, DateTimeOffset? before = null, string? outcome = null, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        var query = $"package={Uri.EscapeDataString(package)}&channel={Uri.EscapeDataString(channel)}&limit={limit}" + (task is null ? "" : $"&task={Uri.EscapeDataString(task)}")
            + (before is { } b ? $"&before={Uri.EscapeDataString(b.UtcDateTime.ToString("O"))}" : "") + (outcome is null ? "" : $"&outcome={Uri.EscapeDataString(outcome)}");
        using var response = await link.SendAsync(HttpMethod.Get, "api/v1/runs?" + query, null, ct);
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"to list the runs of {package}/{channel}" + (task is null ? "" : "/" + task), ct);
        return [.. JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!["runs"]!.AsArray().Select(r => ClientRun.From(r!))];
    }

    /// <summary>One run by id (<c>GET /api/v1/runs/{id}</c>), or null when the runner has none.</summary>
    public async Task<ClientRun?> RunAsync(Guid id, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        using var response = await link.SendAsync(HttpMethod.Get, $"api/v1/runs/{id}", null, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"to read the run {id}", ct);
        return ClientRun.From(JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!);
    }

    /// <summary>
    /// The answer of a run a person waits for (<c>GET /api/v1/runs/{id}/answer?on_behalf_of=</c>, the operator role, by the console that started the run for <paramref name="onBehalfOf"/>): the runner's status and its body as it said them,
    /// <c>state</c> <c>done</c> with <c>answer</c>, <c>running</c>, <c>failed</c> or <c>gone</c>. The answer is taken from the runner's memory, once. A refusal (another person, a missing role) throws in the runner's words.
    /// </summary>
    public async Task<(int Status, JsonObject Body)> RunAnswerAsync(Guid id, string onBehalfOf, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        using var response = await link.SendAsync(HttpMethod.Get, $"api/v1/runs/{id}/answer?on_behalf_of={Uri.EscapeDataString(onBehalfOf)}", null, ct);
        var status = (int)response.StatusCode;
        if (status is not (200 or 202 or 410 or 422)) throw await link.RefusedAsync(response, $"to take the answer of the run {id}", ct);
        return (status, JsonNode.Parse(await response.Content.ReadAsStringAsync(ct)) as JsonObject ?? []);
    }

    /// <summary>The lines of a run's log after line <paramref name="after"/> (<c>GET /api/v1/runs/{id}/logs</c>, the viewer role); null when the runner has no such run.</summary>
    public async Task<IReadOnlyList<ClientLogLine>?> RunLogsAsync(Guid id, long? after = null, int limit = 200, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        using var response = await link.SendAsync(HttpMethod.Get, $"api/v1/runs/{id}/logs?limit={limit}" + (after is { } a ? $"&after={a}" : ""), null, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"to read the log of the run {id}", ct);
        return [.. JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!["lines"]!.AsArray().Select(l => new ClientLogLine((long)l!["id"]!, Time(l["at"])!.Value, (string)l["level"]!, (string?)l["item"], (string)l["message"]!))];
    }

    /// <summary>The completed steps named <paramref name="step"/> across the runs of a task, newest first (<c>GET .../steps/{name}</c>, the viewer role), their results as JSON text.</summary>
    public async Task<IReadOnlyList<ClientStep>> StepsAsync(string package, string channel, string task, string step, int limit = 100, DateTimeOffset? before = null, string? key = null, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        var query = $"limit={limit}" + (before is { } b ? $"&before={Uri.EscapeDataString(b.UtcDateTime.ToString("O"))}" : "") + (key is null ? "" : $"&key={Uri.EscapeDataString(key)}");
        using var response = await link.SendAsync(HttpMethod.Get, TaskPath(package, channel, task) + "/steps/" + Uri.EscapeDataString(step) + "?" + query, null, ct);
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"to read the steps {step} of {package}/{channel}/{task}", ct);
        return [.. JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!["steps"]!.AsArray().Select(s => new ClientStep((string)s!["key"]!, Time(s["started"])!.Value, Time(s["completed"]), s["result"]?.ToJsonString(),
            Guid.TryParse((string?)s["payload"], out var payload) ? payload : null))];
    }

    /// <summary>
    /// Stores <paramref name="value"/> under <paramref name="name"/> (<c>dbdatakit:&lt;service&gt;:&lt;kind&gt;:&lt;name&gt;[:&lt;part&gt;]</c>) in the runner's encrypted store (plan 28c E20d; <c>PUT /api/v1/secrets/{name}</c>, administrator: the pairing must allow the
    /// admin role). The value travels in the body of the paired HTTPS call and is in no message of this client, not even a refusal's. Returns the name the runner stored it under.
    /// </summary>
    public async Task<string> SendSecretAsync(string name, string value, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        using var content = new StringContent(new JsonObject { ["value"] = value }.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await link.SendAsync(HttpMethod.Put, "api/v1/secrets/" + Uri.EscapeDataString(name), content, ct);
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"to store the secret {name}", ct);
        return (string)JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!["name"]!;
    }

    /// <summary>
    /// What the runner's check of one connection slot says (plan 28c E19): <paramref name="Ok"/>, the <paramref name="Step"/> that failed or, when ok, the last that was tried (<c>binding</c>, <c>connection</c>, <c>login</c>, <c>connect</c>), the
    /// <paramref name="Message"/> (it names the slot, the connection and the reference, never a value) and whether a connection was really <paramref name="Connected"/>.
    /// </summary>
    public sealed record BindingCheck(bool Ok, string Step, string Message, bool Connected);

    /// <summary>
    /// The runner's own check run of a binding, the way a run would use it (<c>POST /api/v1/bindings/{channel}/integration/{package}/test</c>, administrator, audited by the runner): the slot is bound in the channel, the connection it names is one the
    /// runner has, every secret its login names resolves for <paramref name="role"/>, and the connection opens. Nothing is run and nothing is changed.
    /// </summary>
    public async Task<BindingCheck> TestBindingAsync(string package, string channel, string slot, string role, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        using var content = new StringContent(new JsonObject { ["slot"] = slot, ["role"] = role }.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await link.SendAsync(HttpMethod.Post, $"api/v1/bindings/{Uri.EscapeDataString(channel)}/integration/{Uri.EscapeDataString(package)}/test", content, ct);
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"to test the binding of {slot} in {package}/{channel}", ct);
        var node = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!;
        return new BindingCheck((bool)node["ok"]!, (string?)node["step"] ?? "", (string?)node["message"] ?? "", (bool?)node["connected"] ?? false);
    }

    /// <summary>The names (never values) the runner's store holds under <paramref name="prefix"/> (administrator).</summary>
    public async Task<IReadOnlyList<string>> SecretNamesAsync(string prefix = "", Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        using var response = await link.SendAsync(HttpMethod.Get, "api/v1/secrets?prefix=" + Uri.EscapeDataString(prefix), null, ct);
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, "for the names of its secrets", ct);
        return [.. JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!["names"]!.AsArray().Select(n => (string)n!)];
    }

    /// <summary>Removes the secret <paramref name="name"/> from the runner's store (administrator).</summary>
    public async Task RemoveSecretAsync(string name, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        using var response = await link.SendAsync(HttpMethod.Delete, "api/v1/secrets/" + Uri.EscapeDataString(name), null, ct);
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"to remove the secret {name}", ct);
    }

    /// <summary>Copies the file a completed step of that name kept as its streamed result (<c>.../steps/{name}/payloads/{id}</c>) into <paramref name="destination"/>; false when the runner has no such result (it is not the task's, or the retention removed it).</summary>
    public async Task<bool> StepPayloadAsync(string package, string channel, string task, string step, Guid payload, Stream destination, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        using var response = await link.SendAsync(HttpMethod.Get, TaskPath(package, channel, task) + "/steps/" + Uri.EscapeDataString(step) + "/payloads/" + payload.ToString("D"), null, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return false;
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, $"to read the result {payload} of the step {step} of {package}/{channel}/{task}", ct);
        await using var body = await response.Content.ReadAsStreamAsync(ct);
        await body.CopyToAsync(destination, ct);
        return true;
    }

    /// <summary>The task's row of the runner's status (<c>GET /api/v1/status</c>: owner, next due, last run, running, queued, paused), or null when the runner lists no such task.</summary>
    public async Task<ClientTaskStatus?> TaskStatusAsync(string package, string channel, string task, Action<string>? log = null, CancellationToken ct = default)
    {
        using var link = await OpenAsync(log, ct);
        using var response = await link.SendAsync(HttpMethod.Get, "api/v1/status", null, ct);
        if (!response.IsSuccessStatusCode) throw await link.RefusedAsync(response, "for its status", ct);
        var status = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!;
        foreach (var t in status["tasks"]?.AsArray() ?? [])
        {
            if ((string?)t!["package"] != package || (string?)t["channel"] != channel || (string?)t["task"] != task) continue;
            ClientLastRun? last = t["last_run"] is JsonObject r
                ? new ClientLastRun((string)r["id"]!, (string)r["outcome"]!, Time(r["started"])!.Value, Time(r["finished"]), (int?)r["attempt"] ?? 1, (long?)r["rows"])
                : null;
            return new ClientTaskStatus(task, (string?)t["owner"] ?? "runner", Time(t["next_due"]), last, (int?)t["running"] ?? 0, (int?)t["queued"] ?? 0, (bool?)t["paused"] ?? false, (string?)t["paused_by"]);
        }

        return null;
    }
}
