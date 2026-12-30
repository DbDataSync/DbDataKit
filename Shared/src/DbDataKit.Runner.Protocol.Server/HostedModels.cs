using DbDataKit.Connections.Api;

namespace DbDataKit.Runner.Protocol.Server;

/// <summary>The connection API of an agent's model as the runner serves it (<c>model/1</c>), and the size cap of one request.</summary>
public static class HostedModels
{
    /// <summary>The API: a task opens it with the agent's name as the slot.</summary>
    public static readonly ConnectionApiId Id = new(DbDataKit.Jobs.ModelApi.Name, DbDataKit.Jobs.ModelApi.Version);

    /// <summary>The most characters of JSON one model request may carry (the conversation, the tools and the options).</summary>
    public const int MaxRequestChars = 4 * 1024 * 1024;
}

/// <summary>What one model turn answered: the response as JSON, the model that answered (<c>connection/model</c>), the tokens it counted and their price (0 when the model has none).</summary>
public sealed record HostedModelAnswer(string ResponseJson, string Model, long InputTokens, long OutputTokens, decimal Cost);

/// <summary>
/// An agent's model the connector runtime opened for a run (<see cref="HostedConnection.Connection"/> of a <see cref="HostedModels.Id"/> open): it holds the provider's client, with the key the runner resolved, and answers one request
/// at a time. The protocol host records each answer as a turn of the handle's conversation.
/// </summary>
public interface IHostedModel : IAsyncDisposable
{
    Task<HostedModelAnswer> ChatAsync(string requestJson, CancellationToken ct);
}
