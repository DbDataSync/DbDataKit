using System.Text.Json;
using System.Text.Json.Nodes;

namespace DbDataKit.Operations;

/// <summary>
/// What a running service answered on a channel of its own (<see cref="OperationMessages"/>): the output and the text a person reads, or the refusal or failure, as the
/// pipeline gave them.
/// </summary>
/// <param name="Output">The operation's output; null when it did not run to the end.</param>
/// <param name="Text">The operation's text for the command line; null when it has none (the output is then printed as JSON).</param>
/// <param name="Error">Why nothing, or not all, was done; null when the call ran.</param>
public sealed record OperationAnswer(JsonObject? Output, string? Text, OperationError? Error)
{
    public bool Ok => Error is null;
}

/// <summary>A running service on this machine that answers operations by name, such as the service's local channel (<c>DbDataKit.Hosting.Local</c>).</summary>
public interface IOperationChannel
{
    /// <summary>Whether the service answers now. False when nothing listens; never throws for that.</summary>
    Task<bool> AnswersAsync(CancellationToken cancellation = default);

    /// <summary>Calls <paramref name="operation"/> (<c>secret set</c>) with <paramref name="input"/> in the running service.</summary>
    /// <exception cref="OperationChannelUnavailableException">Nothing answers, or the operating system does not let this user in; the message says which.</exception>
    Task<OperationAnswer> CallAsync(string operation, JsonObject input, CancellationToken cancellation = default);
}

/// <summary>The running service could not be asked: nothing answered on its channel, or the operating system refused this user. The message is the sentence a person reads.</summary>
public sealed class OperationChannelUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Operations called by name over a channel that carries whole messages, such as a service's local channel. A request is
/// <c>{"operation":"secret set","input":{...}}</c>; the answer is <c>{"output":{...},"text":"..."}</c>, or <c>{"error":{...}}</c> with the body
/// <see cref="OperationError.Answer"/> makes. The call goes through the service's <see cref="OperationPipeline"/> like any other, so its needs, its input check and
/// its audit are the same as on the web.
/// Design: docs/host-service.md#a-services-own-commands
/// </summary>
public static class OperationMessages
{
    /// <summary>The request for <paramref name="operation"/> with <paramref name="input"/>, as UTF-8 JSON.</summary>
    public static byte[] Request(string operation, JsonObject input) =>
        JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["operation"] = operation, ["input"] = input.DeepClone() });

    /// <summary>The answer a service sent; an answer that is not one is a failure that says so.</summary>
    public static OperationAnswer Read(byte[] answer)
    {
        JsonObject? body;
        try { body = JsonNode.Parse(answer) as JsonObject; }
        catch (JsonException ex) { throw new InvalidDataException("The service's answer on its channel is not JSON.", ex); }
        if (body is null) throw new InvalidDataException("The service's answer on its channel is not a JSON object.");
        if (body["error"] is JsonObject error)
        {
            var failed = OperationFailedException.FromAnswer(error, "The service gave no reason.");
            return new OperationAnswer(null, null, new OperationError((string?)error["kind"] ?? OperationErrorKinds.Failed, failed.Message)
            {
                Reason = failed.Reason ?? (string?)error["reason"],
                Code = failed.Code,
                Diagnostics = failed.Diagnostics,
                Details = failed.Details,
            });
        }
        return new OperationAnswer(body["output"] as JsonObject ?? new JsonObject(), (string?)body["text"], null);
    }
}

/// <summary>
/// The service's side of <see cref="OperationMessages"/>: it answers the operations it serves now, as <see cref="Caller"/>, through the pipeline it was given. What it serves
/// can change while it runs (<see cref="Serve"/>), so a service starts its channel before its state is open and adds the operations that need the state once it is.
/// </summary>
/// <param name="caller">Who every call on the channel is: the channel's operating system decided who could connect.</param>
public sealed class OperationMessageHandler(OperationCaller caller)
{
    private (IReadOnlyDictionary<string, Operation> Operations, OperationPipeline Pipeline) _served = (new Dictionary<string, Operation>(), new OperationPipeline());

    /// <summary>The caller every message is answered as.</summary>
    public OperationCaller Caller => caller;

    /// <summary>The operations answered from now on, and the pipeline they run through; replaces what was served before.</summary>
    public void Serve(IEnumerable<Operation> operations, OperationPipeline pipeline)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(pipeline);
        _served = (operations.ToDictionary(o => o.Name, StringComparer.Ordinal), pipeline);
    }

    /// <summary>The answer to one request.</summary>
    public async Task<byte[]> HandleAsync(byte[] request, CancellationToken cancellation)
    {
        var (operations, pipeline) = _served;
        JsonObject? message;
        try { message = JsonNode.Parse(request) as JsonObject; }
        catch (JsonException) { message = null; } // recovery: a message that is not JSON gets the refusal below, as one without an operation
        if (message?["operation"] is not JsonValue named || !named.TryGetValue<string>(out var name))
            return Refused(OperationErrorKinds.Input, "The message is not a JSON object with an operation and its input.");
        if (!operations.TryGetValue(name, out var operation))
            return Refused(OperationErrorKinds.Input, $"This service does not answer '{name}' on this channel{(operations.Count == 0 ? " yet" : $"; it answers {string.Join(", ", operations.Keys.Order(StringComparer.Ordinal))}")}.");
        var result = await pipeline.InvokeAsync(operation, caller, message["input"]?.DeepClone() ?? new JsonObject(), cancellation: cancellation).ConfigureAwait(false);
        if (result.Error is { } error)
        {
            var answer = error.Answer();
            answer["kind"] = error.Kind;
            if (error.Reason is not null) answer["reason"] = error.Reason;
            return JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["error"] = answer });
        }
        return JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["output"] = result.Output!.DeepClone(), ["text"] = operation.TextOf(result.Value!) });
    }

    private static byte[] Refused(string kind, string message)
    {
        var answer = new OperationError(kind, message).Answer();
        answer["kind"] = kind;
        return JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["error"] = answer });
    }
}
