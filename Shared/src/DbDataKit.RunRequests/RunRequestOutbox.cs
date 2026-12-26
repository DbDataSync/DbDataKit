using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DbDataKit.Scheduling;
using DbDataKit.State;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.RunRequests;

/// <summary>A run a Gateway asks its linked Runner group for.</summary>
/// <param name="Id">The request's id, which the Runner runs it under (<see cref="RunRequestProtocol.IdOf"/>).</param>
/// <param name="Task">The task as <c>package/channel/task</c>.</param>
/// <param name="Inputs">The task's inputs as text.</param>
/// <param name="OnBehalfOf">The person the run is for, as the Runner's run and audit name them (<c>Ada Lovelace</c>).</param>
/// <param name="Requester">Who made the request on the Gateway (the person's subject id): only they read its state.</param>
public sealed record RunRequest(Guid Id, string Task, IReadOnlyDictionary<string, string> Inputs, string? OnBehalfOf, string Requester);

/// <summary>Where a request is.</summary>
public enum RunRequestState
{
    /// <summary>In the outbox: the Runner group has not taken it yet (it is away, it is not linked, or the task is busy); it is sent again.</summary>
    Waiting,
    /// <summary>The Runner group took it, and could not be asked since how it is going.</summary>
    Delivered,
    /// <summary>Queued on the Runner group.</summary>
    Queued,
    /// <summary>Running on the Runner group.</summary>
    Running,
    /// <summary>The run ended; <see cref="RunRequestStatus.Succeeded"/> says how.</summary>
    Finished,
    /// <summary>The Runner group refused it (no such task, a task a peer may not start, inputs it does not take); it is not sent again.</summary>
    Refused,
    /// <summary>The Runner group did not take it within <see cref="RunRequestOutboxOptions.Expiry"/>; it left the outbox and never runs.</summary>
    Expired,
}

/// <summary>Why a request waits in the outbox.</summary>
public enum RunRequestWait
{
    /// <summary>It has not been sent yet.</summary>
    NotSent,
    /// <summary>The Gateway group is linked with no Runner group.</summary>
    NotLinked,
    /// <summary>The Runner group could not be reached: no instance answered, or the outbound list refused the connection.</summary>
    Unreachable,
    /// <summary>The trust policy refused the call (<c>403</c>): the rule for the pair of groups is missing.</summary>
    Policy,
    /// <summary>A run of the task is queued or running, and the task takes one at a time.</summary>
    Busy,
    /// <summary>The Runner group answered something else (it is stopping, or failing); the request is sent again.</summary>
    Other,
}

/// <summary>What is known of a request: its state, the run's outcome once it ended, and the words of a refusal, a failure or why it waits.</summary>
/// <param name="Waits">Why it waits, while its state is <see cref="RunRequestState.Waiting"/>.</param>
/// <param name="Runner">The Runner group as messages name it (<c>the Runner group eu</c>), when the Gateway group is linked with one.</param>
public sealed record RunRequestStatus(Guid Id, string Task, string Requester, RunRequestState State, string? Outcome = null, bool? Succeeded = null, string? Message = null, DateTimeOffset? FinishedAt = null,
    RunRequestWait? Waits = null, string? Runner = null, string? OnBehalfOf = null)
{
    /// <summary>Whether nothing more will happen to it.</summary>
    public bool Ended => State is RunRequestState.Finished or RunRequestState.Refused or RunRequestState.Expired;
}

/// <summary>How the outbox behaves; the defaults are what a Gateway runs with.</summary>
public sealed class RunRequestOutboxOptions
{
    /// <summary>How long the sender waits when there is nothing to send and nobody nudged it.</summary>
    public TimeSpan Idle { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The wait before a request that could not be delivered is sent again; it doubles with each try, up to <see cref="LongestRetry"/>.</summary>
    public TimeSpan FirstRetry { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The longest wait between two tries of a request.</summary>
    public TimeSpan LongestRetry { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The wait before a request for a task that was busy is sent again.</summary>
    public TimeSpan BusyRetry { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>The longest one call waits for the Runner group.</summary>
    public TimeSpan CallTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>How often a request that waits for its run asks how it is going.</summary>
    public TimeSpan Poll { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>How long a request may wait in the outbox before it expires (<see cref="RunRequestProtocol.Expiry"/>).</summary>
    public TimeSpan Expiry { get; init; } = RunRequestProtocol.Expiry;
}

/// <summary>
/// The Gateway's outbox of run requests to its linked Runner group. A request is written to the Gateway's state, on the shared work queue of the
/// <c>scheduling</c> module (<see cref="ModuleWorkQueueStore"/>, under the item's run id, which is the request's id), and returns; the sender takes it under
/// a lease and posts it to the Runner group. A request that cannot be delivered (the Runner group is away, not linked, refuses the call by the policy, or
/// the task is busy) stays in the outbox and is sent again after a wait that grows; a refusal of the request itself (no such task) ends it, and a request
/// the Runner group has not taken within <see cref="RunRequestOutboxOptions.Expiry"/> expires and never runs. Because the Runner runs a request under its id,
/// a request delivered twice runs once.
/// <para><see cref="RequestAsync"/> writes a request and waits up to <see cref="RunRequestProtocol.Wait"/> for its run to end, then answers with where it is.</para>
/// Design: docs/suite-trust.md#a-gateway-group-asks-its-runner-group-to-run-a-task
/// </summary>
public sealed class RunRequestOutbox : IDisposable
{
    /// <summary>The kind of the outbox's items on the work queue.</summary>
    public const string Kind = "run-request";

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly ModuleWorkQueueStore _queue;
    private readonly Func<string> _group;
    private readonly Func<RunnerLink?> _link;
    private readonly Func<RunnerLink, CancellationToken, Task<HttpMessageHandler>> _handler;
    private readonly RunRequestOutboxOptions _options;
    private readonly ILogger _log;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _nudge = new(0);
    private readonly Action<RunRequestStatus>? _expired;

    /// <param name="state">The Gateway's state.</param>
    /// <param name="service">The service whose queue the outbox is on (the Gateway's service id).</param>
    /// <param name="group">The Gateway's group, as its suite certificate names it: each group has an outbox of its own.</param>
    /// <param name="link">The linked Runner group as the Gateway's configuration names it now; null when there is none.</param>
    /// <param name="handler">The handler of a call to the Runner group (<see cref="RunnerCalls.Handler"/>).</param>
    /// <param name="expired">Told of each request that expired, once, when it leaves the outbox (the Gateway writes it to its audit).</param>
    public RunRequestOutbox(StateDatabase state, string service, Func<string> group, Func<RunnerLink?> link, Func<RunnerLink, CancellationToken, Task<HttpMessageHandler>> handler,
        RunRequestOutboxOptions? options = null, ILogger? log = null, TimeProvider? time = null, Action<RunRequestStatus>? expired = null)
    {
        _expired = expired;
        _options = options ?? new RunRequestOutboxOptions();
        _queue = new ModuleWorkQueueStore(state, service) { LeaseDuration = _options.CallTimeout + _options.CallTimeout };
        _group = group;
        _link = link;
        _handler = handler;
        _log = log ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The Gateway group the outbox is of now.</summary>
    public string Group => _group();

    private string Owner => "run-requests/" + _group();

    /// <summary>Who this sender is on the queue.</summary>
    public string SenderId { get; } = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid().ToString("N")[..6]}";

    /// <summary>Writes the request to the outbox; false when a request of that id is there already (it is the same request, and nothing is added).</summary>
    public bool Submit(RunRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_queue.FindByRun(request.Id) is not null) return false;
        var payload = new Payload { Task = request.Task, Inputs = new Dictionary<string, string>(request.Inputs, StringComparer.Ordinal), OnBehalfOf = request.OnBehalfOf, Requester = request.Requester, CreatedAt = _time.GetUtcNow() };
        var id = _queue.Enqueue(Owner, Kind, request.Id.ToString("D"), payloadJson: JsonSerializer.Serialize(payload, Json), runId: request.Id);
        _nudge.Release();
        _log.LogInformation("run request {Request} for {Task} written to the outbox", request.Id, request.Task);
        return id == request.Id;
    }

    /// <summary>
    /// Writes the request (or finds it, when it was written before) and waits up to <paramref name="wait"/> (<see cref="RunRequestProtocol.Wait"/>) for its run
    /// to end: the status then, ended or not.
    /// </summary>
    public async Task<RunRequestStatus> RequestAsync(RunRequest request, TimeSpan? wait = null, CancellationToken ct = default)
    {
        Submit(request);
        var until = _time.GetUtcNow() + (wait ?? RunRequestProtocol.Wait);
        while (true)
        {
            var status = await StatusAsync(request.Id, ct).ConfigureAwait(false) ?? throw new InvalidOperationException($"The run request {request.Id} is not in the outbox.");
            if (status.State == RunRequestState.Waiting)
            {
                // the request is sent at once from here, so a person waiting does not wait for the sender's next round
                await SendOnceAsync(ct).ConfigureAwait(false);
                status = await StatusAsync(request.Id, ct).ConfigureAwait(false) ?? status;
            }

            if (status.Ended || _time.GetUtcNow() >= until) return status;
            await Task.Delay(_options.Poll, _time, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Where the request <paramref name="id"/> is: in the outbox, refused, or on the Runner group as the group answers; null when the outbox holds no such request.</summary>
    public async Task<RunRequestStatus?> StatusAsync(Guid id, CancellationToken ct = default)
    {
        if (_queue.FindByRun(id) is not { } item || item.Owner != Owner || Read(item) is not { } payload) return null;
        var linked = _link();
        RunRequestStatus Of(RunRequestState state, string? message = null) => new(id, payload.Task, payload.Requester, state, Message: message, Runner: linked?.Name, OnBehalfOf: payload.OnBehalfOf);
        switch (item.Status)
        {
            case WorkItemStatus.Cancelled when payload.Expired is not null: return Of(RunRequestState.Expired, payload.Expired);
            case WorkItemStatus.Failed or WorkItemStatus.Cancelled: return Of(RunRequestState.Refused, payload.Refused);
            case not WorkItemStatus.Done:
                // past its expiry it is expired already: the sender's next pass takes it out of the outbox and writes the audit
                return Expires(payload) ? Of(RunRequestState.Expired, ExpiredWords(payload))
                    : Of(RunRequestState.Waiting, payload.LastError) with { Waits = payload.Waits ?? (linked is null ? RunRequestWait.NotLinked : RunRequestWait.NotSent) };
        }

        if (linked is not { } link) return Of(RunRequestState.Delivered, "This Gateway group is linked with no Runner group now, so it cannot ask how the run is going.");
        try
        {
            using var http = await ClientAsync(link, ct).ConfigureAwait(false);
            using var response = await http.GetAsync(new Uri(link.Url, RunRequestProtocol.Route(Prefix) + "/" + id.ToString("D")), ct).ConfigureAwait(false);
            var body = await BodyAsync(response, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return Of(RunRequestState.Delivered, $"{link.Name} answered {(int)response.StatusCode} when asked how the run is going: {Error(body)}");
            var state = (string?)body?["state"] switch
            {
                RunRequestProtocol.States.Queued => RunRequestState.Queued,
                RunRequestProtocol.States.Running => RunRequestState.Running,
                RunRequestProtocol.States.Finished => RunRequestState.Finished,
                _ => RunRequestState.Delivered,
            };
            return new RunRequestStatus(id, payload.Task, payload.Requester, state, (string?)body?["outcome"], body?["succeeded"]?.GetValue<bool>(), (string?)body?["message"],
                DateTimeOffset.TryParse((string?)body?["finished_at"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var at) ? at : null,
                Runner: link.Name, OnBehalfOf: payload.OnBehalfOf);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            // recovery: the request was delivered and the run goes on; the answer says the Runner group could not be asked, and the next read asks again
            return Of(RunRequestState.Delivered, $"{link.Name} could not be asked how the run is going: {ex.Message}");
        }
    }

    /// <summary>Sends what is due, once through; the count of requests it handled.</summary>
    public async Task<int> SendOnceAsync(CancellationToken ct = default)
    {
        var handled = 0;
        _queue.ReleaseExpired();
        while (_queue.TryClaimNext(Owner, SenderId) is { } item)
        {
            ct.ThrowIfCancellationRequested();
            await DeliverAsync(item, ct).ConfigureAwait(false);
            handled++;
        }

        return handled;
    }

    /// <summary>The sender: sends what is due, then waits for a new request or <see cref="RunRequestOutboxOptions.Idle"/>, until <paramref name="ct"/> stops it.</summary>
    [DbDataKit.Failures.FailureEdge("each pass of the run request outbox")]
    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await SendOnceAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                // recovery: the next pass tries again; a request held by this pass goes back to the outbox when its lease runs out
                DbDataKit.Failures.FailureLog.Fail(_log, ex, "a pass of the run request outbox", level: LogLevel.Warning);
            }

            try { await _nudge.WaitAsync(_options.Idle, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private const string Prefix = "/api/v1";

    public void Dispose() => _nudge.Dispose();

    private async Task DeliverAsync(WorkItem item, CancellationToken ct)
    {
        if (Read(item) is not { } payload)
        {
            _queue.TryFinish(item.Id, SenderId, WorkItemStatus.Failed);
            _log.LogWarning("run request {Request} in the outbox could not be read, and is dropped", item.RunId);
            return;
        }

        if (Expires(payload))
        {
            ExpireClaimed(item, payload);
            return;
        }

        if (_link() is not { } link)
        {
            Retry(item, payload, RunRequestWait.NotLinked, "This Gateway group is linked with no Runner group; the request waits until it is linked with one.");
            return;
        }

        HttpStatusCode status;
        JsonNode? body;
        try
        {
            using var http = await ClientAsync(link, ct).ConfigureAwait(false);
            var request = new JsonObject
            {
                ["id"] = item.RunId.ToString("D"), ["task"] = payload.Task,
                ["inputs"] = new JsonObject([.. payload.Inputs.Select(i => KeyValuePair.Create(i.Key, (JsonNode?)JsonValue.Create(i.Value)))]),
                ["on_behalf_of"] = payload.OnBehalfOf,
            };
            using var response = await http.PostAsJsonAsync(new Uri(link.Url, RunRequestProtocol.Route(Prefix)), request, ct).ConfigureAwait(false);
            status = response.StatusCode;
            body = await BodyAsync(response, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or DbDataKit.Outbound.OutboundRefusedException && !ct.IsCancellationRequested)
        {
            // retry: the request stays in the outbox with the reason, and is sent again after the wait
            Retry(item, payload, RunRequestWait.Unreachable, $"{link.Name} could not be reached: {ex.Message}");
            return;
        }

        if (status == HttpStatusCode.Accepted || status == HttpStatusCode.OK)
        {
            _queue.TrySetPayload(item.Id, SenderId, JsonSerializer.Serialize(payload with { DeliveredAt = _time.GetUtcNow(), LastError = null }, Json));
            _queue.TryFinish(item.Id, SenderId, WorkItemStatus.Done);
            _log.LogInformation("run request {Request} for {Task} delivered to {Runner}", item.RunId, payload.Task, link.Name);
        }
        else if ((string?)body?["code"] is RunRequestProtocol.Codes.Busy)
            Retry(item, payload, RunRequestWait.Busy, $"A run of {payload.Task} is queued or running on {link.Name}, and the task takes one at a time; the request waits for it.", _options.BusyRetry);
        else if (status is HttpStatusCode.NotFound or HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity)
        {
            var refused = $"{link.Name} refused the request: {Error(body)}";
            _queue.TrySetPayload(item.Id, SenderId, JsonSerializer.Serialize(payload with { Refused = refused }, Json));
            _queue.TryFinish(item.Id, SenderId, WorkItemStatus.Failed);
            _log.LogWarning("run request {Request} for {Task}: {Refused}", item.RunId, payload.Task, refused);
        }
        else
            // the policy's refusal (403), a Runner that is stopping (503) or failing: an administrator or time fixes it, so the request waits
            Retry(item, payload, status == HttpStatusCode.Forbidden ? RunRequestWait.Policy : RunRequestWait.Other, $"{link.Name} answered {(int)status}: {Error(body)}");
    }

    private bool Expires(Payload payload) => _time.GetUtcNow() - payload.CreatedAt >= _options.Expiry;

    private string ExpiredWords(Payload payload) =>
        $"The request waited {Span(_options.Expiry)} and the Runner group did not take it{(payload.LastError is { } why ? $" ({why})" : "")}; the task was not run.";

    private static string Span(TimeSpan span) => span.TotalHours >= 1 && span.TotalHours == Math.Floor(span.TotalHours)
        ? $"{span.TotalHours:0} hour{(span.TotalHours == 1 ? "" : "s")}" : $"{span.TotalMinutes:0} minutes";

    private void ExpireClaimed(WorkItem item, Payload payload)
    {
        var words = ExpiredWords(payload);
        _queue.TrySetPayload(item.Id, SenderId, JsonSerializer.Serialize(payload with { Expired = words }, Json));
        _queue.TryFinish(item.Id, SenderId, WorkItemStatus.Cancelled);
        _log.LogWarning("run request {Request} for {Task} expired in the outbox: {Why}", item.RunId, payload.Task, words);
        var status = new RunRequestStatus(item.RunId, payload.Task, payload.Requester, RunRequestState.Expired, Message: words, OnBehalfOf: payload.OnBehalfOf);
        try { _expired?.Invoke(status); }
        catch (Exception ex)
        {
            // recovery: the request has left the outbox either way; the log keeps the expiry the audit could not take
            _log.LogWarning(ex, "the expiry of run request {Request} for {Task} could not be written to the audit", item.RunId, payload.Task);
        }
    }

    private void Retry(WorkItem item, Payload payload, RunRequestWait waits, string why, TimeSpan? after = null)
    {
        var attempts = payload.Attempts + 1;
        var wait = after ?? TimeSpan.FromTicks(Math.Min(_options.LongestRetry.Ticks, _options.FirstRetry.Ticks << Math.Min(attempts - 1, 20)));
        _queue.TrySetPayload(item.Id, SenderId, JsonSerializer.Serialize(payload with { Attempts = attempts, LastError = why, Waits = waits }, Json));
        _queue.Defer(item.Id, SenderId, _time.GetUtcNow() + wait);
        _log.LogInformation("run request {Request} for {Task} waits in the outbox ({Attempts} tries): {Why}", item.RunId, payload.Task, attempts, why);
    }

    private async Task<HttpClient> ClientAsync(RunnerLink link, CancellationToken ct) =>
        new(await _handler(link, ct).ConfigureAwait(false), disposeHandler: true) { Timeout = _options.CallTimeout };

    private static async Task<JsonNode?> BodyAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (text.Length == 0) return null;
        try { return JsonNode.Parse(text); }
        // recovery: an answer that is not JSON (a proxy's page) is kept as its text, which the reason of a refusal or a retry quotes
        catch (JsonException) { return JsonValue.Create(text); }
    }

    private static string Error(JsonNode? body) => body is JsonObject o ? (string?)o["error"] ?? (string?)o["message"] ?? o.ToJsonString() : body?.ToString() ?? "no reason given";

    private Payload? Read(WorkItem item)
    {
        if (item.PayloadJson is null) return null;
        try { return JsonSerializer.Deserialize<Payload>(item.PayloadJson, Json); }
        catch (JsonException ex)
        {
            // recovery: an item that cannot be read is dropped from the outbox, with the reason in the log
            _log.LogWarning(ex, "run request {Request} in the outbox is not readable", item.RunId);
            return null;
        }
    }

    /// <summary>What an item of the outbox carries: the request, and what its tries learned.</summary>
    private sealed record Payload
    {
        public required string Task { get; init; }
        public Dictionary<string, string> Inputs { get; init; } = [];
        public string? OnBehalfOf { get; init; }
        public required string Requester { get; init; }
        public DateTimeOffset CreatedAt { get; init; }
        public int Attempts { get; init; }
        public string? LastError { get; init; }
        public string? Refused { get; init; }
        public DateTimeOffset? DeliveredAt { get; init; }
        public RunRequestWait? Waits { get; init; }
        public string? Expired { get; init; }
    }
}
