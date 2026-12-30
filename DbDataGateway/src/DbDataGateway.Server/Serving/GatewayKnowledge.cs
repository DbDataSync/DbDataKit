using DbDataKit.Knowledge;
using DbDataKit.Knowledge.Cli;
using DbDataKit.Serving;
using DbDataKit.State;
using DbDataGateway.Server.Configuration;

namespace DbDataGateway.Server.Serving;

/// <summary>What one pass of the knowledge module did: the versions it staged here, the ones it refused (with why), the ones it activated, and the chunks it embedded for the versions served.</summary>
public sealed record KnowledgePass(IReadOnlyList<StageReport> Staged, IReadOnlyList<(string Project, int Version, string Reason)> Refused, IReadOnlyList<(string Project, int Version)> Activated, int Embedded);

/// <summary>
/// The Gateway's <c>knowledge</c> module: it follows the knowledge projects published to the group (the kind <c>knowledge-project</c>) through the instance's <see cref="DefinitionFollower"/>, like the semantic models and the apps, and
/// serves each from an index of its own per version (<see cref="KnowledgeProjectModule"/>). A version is published <i>staged</i>: each instance that serves the module checks every item of it, writes its words and embeds its changed chunks into an
/// index beside the one served (<see cref="PassAsync"/>), and reports preparing, then ready or failed, in the group's status of the definition. Whichever instance finds every live instance of the module ready activates the version, so a
/// search never sees half a version on any instance; a rollback moves the channel back to the previous version, whose index is still there. A version this instance refuses (a file that does not check, a signature the group does not accept,
/// a format it does not read) is reported failed with the reason, nothing is activated, and the version served keeps serving.
/// Design: docs/knowledge.md#the-gateways-knowledge-module
/// </summary>
public sealed class GatewayKnowledge : IDefinitionSubscriber, IServingModule
{
    /// <summary>Who an activation by the module is recorded as, in the definition's history.</summary>
    public const string Activator = "the knowledge module";

    private readonly DefinitionPublisher _publisher;
    private readonly DefinitionStore _store;
    private readonly Func<string> _instance;
    private readonly Func<IReadOnlyCollection<string>> _live;
    private readonly Func<string?> _embeddingProblem;
    private readonly Func<DefinitionVersion, string?>? _gate;
    private readonly string? _vectorsProblem;
    private readonly Action<string>? _problem;
    private volatile bool _started;
    private volatile bool _draining;

    /// <param name="state">The group's state: its definitions, their files and the status each instance reports.</param>
    /// <param name="index">The same database with the knowledge module's tables (<see cref="State.GatewayState.OpenKnowledge"/>).</param>
    /// <param name="vectors">Whether <paramref name="index"/> holds vectors; <paramref name="vectorsProblem"/> says why not.</param>
    /// <param name="instance">This instance's key among the group's live instances.</param>
    /// <param name="live">The keys of the live instances that serve the module (the ones whose row says they read <c>knowledge-project</c>).</param>
    /// <param name="embeddings">The embedding model bound to the channel now, or null (words only).</param>
    /// <param name="embeddingProblem">Why a model published to the channel is not used, or null.</param>
    /// <param name="gate">What the instance checks of a version before it stages it (its signature against the group's trust store): the sentence that refuses it, or null.</param>
    /// <param name="channel">The channel this instance serves.</param>
    /// <param name="problem">Told of a version this instance refused, in words.</param>
    public GatewayKnowledge(StateDatabase state, StateDatabase index, bool vectors, string? vectorsProblem, Func<string> instance, Func<IReadOnlyCollection<string>> live, Func<EmbeddingBinding?> embeddings,
        Func<string?>? embeddingProblem = null, Func<DefinitionVersion, string?>? gate = null, string channel = DefinitionStore.Production, Action<string>? problem = null, TimeProvider? time = null)
    {
        var payloads = new PayloadStore(state);
        _publisher = new DefinitionPublisher(state, ServingKinds.All, payloads, ServingKinds.TargetType);
        _store = new DefinitionStore(state);
        _instance = instance;
        _live = live;
        _embeddingProblem = embeddingProblem ?? (() => null);
        _gate = gate;
        _vectorsProblem = vectors ? null : vectorsProblem;
        _problem = problem;
        Channel = channel;
        Module = new KnowledgeProjectModule(_publisher, payloads, new KnowledgeStore(index), vectors ? new KnowledgeVectorStore(index) : null, channel, embeddings, time: time);
    }

    /// <summary>The channel this instance serves.</summary>
    public string Channel { get; }

    /// <summary>The projects served, their indexes and what reads them under a caller's rules.</summary>
    public KnowledgeProjectModule Module { get; }

    public string Name => GatewayModules.Knowledge;

    public string Kind => KnowledgeDefinitions.Kind;

    public DefinitionFormats Formats => Module.Formats;

    /// <summary>The follower's call: the channel now serves <paramref name="current"/> of the project (an activation, a switch, a rollback), or nothing (<c>null</c>, retired). The index of the version is there when it was staged; a search reads it from now on.</summary>
    public void Apply(string name, DefinitionVersion? current) => Module.Apply(name, current);

    /// <summary>
    /// Stages here every version the channel has staged that this instance has not reported on, activates each one every live instance has ready, and gives the served versions' chunks the vectors they lack. Safe to run again: a
    /// version reported ready or failed is not staged twice, and an index already built is not written or embedded again.
    /// </summary>
    public async Task<KnowledgePass> PassAsync(CancellationToken cancellation = default)
    {
        var staged = new List<StageReport>();
        var refused = new List<(string, int, string)>();
        var activated = new List<(string, int)>();
        var instance = _instance();
        foreach (var head in _publisher.Heads(Kind, Channel))
        {
            if (head.Staged is not { } version) continue;
            var mine = _publisher.Status.List(Kind, head.Name, Channel).FirstOrDefault(s => s.Instance == instance && !s.Gone);
            if (mine is not { State: InstanceStates.Ready or InstanceStates.Failed } || mine.Version != version)
            {
                if (_store.Get(Kind, head.Name, version) is not { } candidate) continue;
                if (Refusal(candidate) is { } reason)
                {
                    Report(head.Name, version, InstanceStates.Failed, reason);
                    refused.Add((head.Name, version, reason));
                    continue;
                }
                Report(head.Name, version, InstanceStates.Preparing);
                try
                {
                    var report = await Module.StageAsync(head.Name, version, cancellation).ConfigureAwait(false);
                    Report(head.Name, version, InstanceStates.Ready, note: Describe(report));
                    staged.Add(report);
                }
                catch (KnowledgeStageRefusedException ex)
                {
                    // recovery: the refusal is this instance's report on the version (failed, with the files and lines), so nothing activates it and the version served keeps serving
                    Report(head.Name, version, InstanceStates.Failed, ex.Message);
                    refused.Add((head.Name, version, ex.Message));
                    continue;
                }
            }
            else if (mine.State == InstanceStates.Failed) continue;

            // whichever instance finds every live instance ready moves the channel; another that got there first leaves nothing to do
            var outcome = _publisher.ActivateIfAllReady(Kind, head.Name, _live(), Activator, Channel);
            if (outcome.Activated && !outcome.AlreadyDone) activated.Add((head.Name, version));
        }
        var embedded = await Module.CompleteVectorsAsync(cancellation).ConfigureAwait(false);
        return new KnowledgePass(staged, refused, activated, embedded);
    }

    // a version this instance does not take: a format it does not read, or one the group's signature rules refuse
    private string? Refusal(DefinitionVersion version) =>
        DefinitionFormat.Refusal(Kind, version.Name, version.Version, version.Format, Formats, "this instance") ?? _gate?.Invoke(version);

    private void Report(string project, int version, string state, string? error = null, string? note = null)
    {
        _publisher.Status.Report(_instance(), Kind, project, Channel, version, state, error, note);
        if (state == InstanceStates.Failed) _problem?.Invoke($"The knowledge project '{project}' version {version} is not staged on this instance, and the version served keeps serving: {error}");
    }

    private static string Describe(StageReport report) =>
        $"{report.Items} items ({report.Unchanged} unchanged); {report.ChunksCopied} vectors taken over, {report.ChunksEmbedded} embedded, {report.ChunksFailed} failed" + (report.Problem is null ? "" : $"; {report.Problem}");

    public Task StartAsync(IServingServices services, CancellationToken cancellationToken = default)
    {
        _started = true;
        return Task.CompletedTask;
    }

    public Task DrainAsync(CancellationToken cancellationToken = default)
    {
        _draining = true;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        _started = false;
        return Task.CompletedTask;
    }

    /// <summary>Down before it starts, degraded while it drains or while a published embedding model cannot be used here; the words always answer, and an engine without vectors is said in the detail.</summary>
    public ServingHealth Health()
    {
        if (!_started) return new ServingHealth(ServingHealthState.Down, "not started");
        if (_draining) return new ServingHealth(ServingHealthState.Degraded, "draining");
        if (_embeddingProblem() is { } problem) return new ServingHealth(ServingHealthState.Degraded, problem);
        return new ServingHealth(ServingHealthState.Ok, _vectorsProblem is null ? null : $"searched by words only: {_vectorsProblem}");
    }
}
