using System.Net;
using DbDataKit.Agents;
using DbDataKit.Agents.Providers;
using DbDataKit.Connections;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Bindings;
using DbDataKit.Connectors.Hosted;
using DbDataKit.Outbound;
using DbDataKit.Runner.Protocol.Server;
using DbDataKit.Secrets;
using Microsoft.Extensions.AI;

namespace DbDataKit.Runner.Connectors;

/// <summary>
/// The model of an agent a run was given (<c>model/1</c>): the binding's text names one or more choices, <c>connection/model</c>, the first the agent's model and the rest the ones that take over when it fails. Each connection is a
/// <c>model-provider</c> connection the runner holds (a copy the console sent: its key is a secret reference, resolved here). The provider's address is checked against the outbound list, and so is every connection its client opens.
/// The task gets a handle; the key never leaves this process.
/// Design: docs/agent-tools.md#unattended-agents-on-a-runner
/// </summary>
public sealed partial class RunnerConnectorRuntime
{
    /// <summary>The operation each model call is audited and traced as.</summary>
    public const string ModelChatOperation = "model.chat";

    private async Task<HostedConnection> OpenModelAsync(HostedOpenRequest request, CancellationToken ct)
    {
        var binding = new HostedBinding(request.RunId, request.Task, request.Slot, request.Connection, request.Api, "model", ReadOnly: true, request.DryRun);
        var calls = new HostedCalls(binding, _options.Audit, _options.Log, _options.Time);
        var started = _options.Time.GetTimestamp();
        var opened = new List<(ModelBinding Binding, ModelEntry Model, HttpClient Http)>();
        try
        {
            var entries = BindingValueText.Decode(request.Connection, wantsModel: true, BindingValueText.MostModelChoices, out var problem)
                ?? throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Other, "binding-unreadable"), $"The model binding of the agent '{request.Slot}' does not read: {problem}");
            foreach (var entry in entries) opened.Add(await OpenProviderAsync(request.Slot, entry, ct).ConfigureAwait(false));
            var client = new FallbackChatClient([.. opened.Select(o => o.Binding)], new AgentRunContext(request.Task.ToString(), request.Slot, "runner"), worthRetrying: ModelProviderException.WorthRetrying);
            var prices = opened.ToDictionary(o => o.Binding.Name, o => o.Model.Price, StringComparer.Ordinal);
            calls.Record("open", null, HostedCallOutcome.Succeeded, null, default, _options.Time.GetElapsedTime(started), null);
            var first = opened[0].Binding.Name;
            return new HostedConnection(new HostedModel(client, prices, calls, [.. opened.Select(o => o.Http)]), request.Api, first, "model", ReadOnly: true);
        }
        catch (Exception e) when (Opened(e) is { } failure)
        {
            foreach (var (_, _, http) in opened) http.Dispose();
            var outcome = failure.Failure.Kind == ConnectionApiFailureKind.Permission ? HostedCallOutcome.Refused : HostedCallOutcome.Failed;
            calls.Record("open", null, outcome, failure.Failure.Code, default, _options.Time.GetElapsedTime(started), outcome == HostedCallOutcome.Refused ? failure.Message : null);
            if (ReferenceEquals(failure, e)) throw;
            throw failure;
        }
    }

    /// <summary>One choice of a model binding: the provider connection read, the model allowed by it, its key resolved, its address checked, and its client.</summary>
    private async Task<(ModelBinding, ModelEntry, HttpClient)> OpenProviderAsync(string agent, BindingEntry entry, CancellationToken ct)
    {
        ConnectionDefinition? definition;
        try { definition = catalog.Find(entry.Connection); }
        catch (InvalidDataException e) { throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Other, "connection-unreadable"), $"The connection '{entry.Connection}' the agent '{agent}' is bound to cannot be read: {e.Message}", e); }
        if (definition is null)
            throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.NotFound, "connection-unknown"),
                $"The agent '{agent}' is bound to the connection '{entry.Connection}', which this runner does not know. Send it from the console's Connections page.");
        if (definition.KindName != ConnectionKinds.ModelProvider)
            throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Unsupported, "api-mismatch"),
                $"The agent '{agent}' is bound to the connection '{entry.Connection}', a {definition.KindName} connection; an agent's model is a {ConnectionKinds.ModelProvider} connection.");
        var provider = ModelProviderConnection.From(definition);
        if (provider.IsExternal || provider.Purpose != "chat")
            throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Unsupported, "not-a-chat-model"),
                $"The connection '{entry.Connection}' is not a chat model provider (it is {(provider.IsExternal ? "an external model connection" : $"for {provider.Purpose}")}), so the agent '{agent}' cannot use it.");
        var model = provider.Model(entry.Model!)
            ?? throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, "model-not-allowed"),
                $"The connection '{entry.Connection}' does not allow the model '{entry.Model}' the agent '{agent}' is bound to; it allows {string.Join(", ", provider.Models.Select(m => m.Id))}.");

        SocketsHttpHandler? handler = _options.HttpHandler?.Invoke();
        if (_options.Outbound is { } gate)
        {
            if (Uri.TryCreate(provider.Endpoint, UriKind.Absolute, out var endpoint) && OutboundDestination.FromUri(endpoint) is { } destination) gate.Check(OutboundOperation, destination);
            else if (gate.List.Restricted)
                throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, "outbound-unknown"),
                    $"The connection '{entry.Connection}' was not opened: it names no address the runner can check against the outbound list.");
            handler = gate.CreateHttpHandler(OutboundOperation, handler);
        }

        string? key = null;
        if (provider.ApiKeySecret is { } reference)
        {
            using var value = await secrets.ResolveAsync(SecretRef.Parse(reference), ct).ConfigureAwait(false);
            key = value.RevealString();
        }

        var http = new HttpClient(handler ?? new SocketsHttpHandler(), disposeHandler: true) { Timeout = TimeSpan.FromSeconds(120) };
        return (new ModelBinding($"{provider.Name}/{model.Id}", ProviderClients.Create(provider, model, key, http), provider.Cloud), model, http);
    }

    /// <summary>
    /// An agent's model held for a run: one request at a time (the turns of one conversation follow each other), each traced and audited as <see cref="ModelChatOperation"/>, its failure classified for the task. The answer names
    /// the model that gave it and its price.
    /// </summary>
    private sealed class HostedModel(FallbackChatClient client, IReadOnlyDictionary<string, ModelPrice?> prices, HostedCalls calls, IReadOnlyList<HttpClient> http) : IHostedModel
    {
        private readonly SemaphoreSlim _one = new(1, 1);

        public async Task<HostedModelAnswer> ChatAsync(string requestJson, CancellationToken ct)
        {
            await _one.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await calls.Run(ModelChatOperation, null, async () =>
                {
                    ExchangedRequest request;
                    try { request = ModelExchange.ReadRequest(requestJson); }
                    catch (System.Text.Json.JsonException e) { throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Syntax, "request-unreadable"), $"The model request does not read: {e.Message}", e); }

                    ChatResponse response;
                    try { response = await client.GetResponseAsync(request.Messages, ModelExchange.OptionsOf(request), ct).ConfigureAwait(false); }
                    catch (Exception e) when (e is not (OperationCanceledException or ConnectionApiException))
                    {
                        throw new ConnectionApiException(new ConnectionApiFailure(KindOf(e), "model-failed"), e.Message, e);
                    }

                    var model = client.LastAnswered ?? prices.Keys.First();
                    long input = response.Usage?.InputTokenCount ?? 0, output = response.Usage?.OutputTokenCount ?? 0;
                    var cost = prices.GetValueOrDefault(model)?.CostOf(input, output) ?? 0m;
                    return new HostedModelAnswer(ModelExchange.Response(response), model, input, output, cost);
                }, a => new CallMeasure(Bytes: a.ResponseJson.Length)).ConfigureAwait(false);
            }
            finally { _one.Release(); }
        }

        /// <summary>How a provider's failure reaches the task: a refused key is a login failure, a rate limit is one, a temporary failure is the service being unavailable.</summary>
        private static ConnectionApiFailureKind KindOf(Exception e) => e switch
        {
            ModelProviderException { Status: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } => ConnectionApiFailureKind.Login,
            ModelProviderException { Status: HttpStatusCode.TooManyRequests } => ConnectionApiFailureKind.RateLimited,
            ModelProviderException { Temporary: true } => ConnectionApiFailureKind.Unavailable,
            _ => ConnectionApiFailureKind.Other,
        };

        public ValueTask DisposeAsync()
        {
            client.Dispose();
            foreach (var h in http) h.Dispose();
            _one.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
