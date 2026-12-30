using System.Runtime.CompilerServices;
using DbDataKit.Jobs.Api;
using Microsoft.Extensions.AI;

namespace DbDataKit.Agents.Runner;

/// <summary>
/// The model of an agent as the agent loop sees it (<see cref="IChatClient"/>), held by the Runner: the model opens on the first request (one conversation, which the Runner records turn by turn), each request crosses as JSON
/// (<see cref="ModelExchange"/>), and the answer comes back whole. A streaming request is answered as one update. The key and the provider's address stay with the Runner.
/// </summary>
public sealed class HostedChatClient(IRunAgents agents, string agent) : IChatClient, IAsyncDisposable
{
    private readonly SemaphoreSlim _open = new(1, 1);
    private IModelConnection? _model;

    /// <summary>What the next turn is given (<c>layer/id@version</c>, comma separated), kept with the turn's record; set by the caller before each turn.</summary>
    public string? ContextRecord { get; set; }

    /// <summary>The model that answered the last request (<c>connection/model</c>), or null before the first.</summary>
    public string? LastModel { get; private set; }

    /// <summary>What the turns so far cost, as the model's connection prices them.</summary>
    public decimal Cost { get; private set; }

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var model = await ModelAsync(cancellationToken).ConfigureAwait(false);
        var answer = await model.ChatAsync(ModelExchange.Request(messages, options), ContextRecord, cancellationToken).ConfigureAwait(false);
        LastModel = answer.Model;
        Cost += answer.Cost;
        return ModelExchange.ReadResponse(answer.ResponseJson);
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        foreach (var update in response.ToChatResponseUpdates()) yield return update;
    }

    private async Task<IModelConnection> ModelAsync(CancellationToken ct)
    {
        if (_model is { } open) return open;
        await _open.WaitAsync(ct).ConfigureAwait(false);
        try { return _model ??= await agents.OpenModelAsync(agent, ct).ConfigureAwait(false); }
        finally { _open.Release(); }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public async ValueTask DisposeAsync()
    {
        if (_model is { } model)
        {
            _model = null;
            await model.DisposeAsync().ConfigureAwait(false);
        }
        _open.Dispose();
    }

    /// <summary>Closes the model the way <see cref="DisposeAsync"/> does; prefer that one.</summary>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}
