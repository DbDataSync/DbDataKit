using System.Globalization;
using DbDataKit.Runner.Execution;
using DbDataKit.Runner.Scheduler;
using DbDataKit.Sandbox;
using DbDataKit.State;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Runner.Staging;

/// <summary>A staged version cannot be prepared on this instance; the message is what the instance's status says.</summary>
public sealed class StagingFailedException(string message, Exception? inner = null) : InvalidOperationException(message, inner);

/// <summary>Settings of one instance's staging follower.</summary>
public sealed class StagingOptions
{
    /// <summary>This instance's id (the runner module's instance row); null while the engine has not registered. Nothing is prepared before there is one.</summary>
    public required Func<Guid?> Instance { get; init; }

    /// <summary>How long an instance may be silent before it is not live to the group (the group's lease).</summary>
    public TimeSpan Lease { get; init; } = TimeSpan.FromSeconds(90);

    /// <summary>How often the follower looks for staged versions.</summary>
    public TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>What is wrong with the contracts a package was built against and the newer manifest keys it uses, in words (null: this runner can serve it). Null: nothing is checked here.</summary>
    public Func<PackageManifest, string?>? Contracts { get; init; }

    /// <summary>
    /// The platform this runner is (<see cref="RuntimePlatforms.Current"/> when null). A runtime package for another platform is not fetched here; a definition's runtime is the one of this platform; a package built for another
    /// platform fails staging.
    /// </summary>
    public string? Platform { get; init; }

    /// <summary>What this instance checks of a version before it prepares it (plan 30 PB03: its signature against the group's trust store): the sentence that refuses it, or null. Null: nothing is checked here.</summary>
    public Func<DefinitionVersion, string?>? Gate { get; init; }

    /// <summary>
    /// How often the follower removes from this instance's artifact cache the files no version needs any more (<see cref="ArtifactKeep"/>): a version pruned, or no longer active, staged or previous in any channel, gives
    /// its disk back. Null: never.
    /// </summary>
    public TimeSpan? Evict { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Where this instance's sandboxed runs read the packages it shared (the sandbox launcher or the host service), or null when its runs are not sandboxed. With it, each
    /// <see cref="Evict"/> also removes the shared folder of every version that is no longer active, staged or previous in any channel (<see cref="StagingFollower.UnshareAsync"/>).
    /// </summary>
    public ISandboxClient? Shares { get; init; }

    /// <summary>The service the audit rows of removed shares name.</summary>
    public string AuditService { get; init; } = AuthorCodePolicy.DefaultAuditService;

    public ILogger? Logger { get; init; }
}

/// <summary>What one pass of the follower did.</summary>
public sealed record StagingPass(IReadOnlyList<string> Prepared, IReadOnlyList<string> Failed, IReadOnlyList<string> Activated);

/// <summary>
/// Staging on the runner (plan 30 section 3.1, plan 28a R17): one per instance. For every STAGED version of an <c>integration</c> it prepares the version here and reports <c>preparing</c>, then <c>ready</c> or <c>failed</c>
/// through the <see cref="InstanceStatusStore"/>: it materializes the files through the artifact cache (every hash verified), checks the contracts the package was built against, validates the manifest again, asks
/// <see cref="RoutingCheck.CanActivate"/> for every task's required labels, and dry-runs the progress migration against the progress stored now, putting the plan and its losses into the status. Whichever instance finds every live
/// instance ready activates the version (<see cref="PackageActivator"/>), unless the dry run lists losses: those wait for an administrator's confirmation. It also keeps this instance's <c>active</c> rows true.
/// </summary>
public sealed class StagingFollower
{
    public const string Kind = PackageActivator.Kind;

    private readonly StateDatabase _state;
    private readonly DefinitionPublisher _publisher;
    private readonly DefinitionStore _store;
    private readonly ArtifactCache _cache;
    private readonly PackageActivator _activator;
    private readonly StagingOptions _options;
    private readonly RunnerInstances _instances;

    public StagingFollower(StateDatabase state, DefinitionPublisher publisher, ArtifactCache cache, PackageActivator activator, StagingOptions options)
    {
        _state = state;
        _publisher = publisher;
        _store = new DefinitionStore(state);
        _cache = cache;
        _activator = activator;
        _options = options;
        _instances = new RunnerInstances(state);
    }

    private long _passes;

    /// <summary>How many passes of <see cref="RunAsync"/> have ended (a failed one too), so a caller can wait for the follower to have looked again rather than for a length of time.</summary>
    public long Passes => Interlocked.Read(ref _passes);

    /// <summary>Looks for staged versions until <paramref name="ct"/> ends.</summary>
    [DbDataKit.Failures.FailureEdge("each pass of the staging follower")]
    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await PassAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                if (_options.Logger is { } logger) DbDataKit.Failures.FailureLog.Fail(logger, ex, "a staging pass", level: Microsoft.Extensions.Logging.LogLevel.Warning);
            }

            Interlocked.Increment(ref _passes);

            if (_options.Evict is { } every && _state.Time.GetUtcNow() - _evicted >= every)
            {
                _evicted = _state.Time.GetUtcNow();
                try
                {
                    await UnshareAsync(ct).ConfigureAwait(false);
                    await EvictAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    // the loop's edge, like a failed pass: what could not be removed now is only disk space, and the next look tries again
                    _options.Logger?.LogWarning(ex, "Removing unused files from the artifact cache failed: {Message}", ex.Message);
                }
            }

            try { await Task.Delay(_options.Poll, _state.Time, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private DateTimeOffset _evicted = DateTimeOffset.MinValue;

    /// <summary>
    /// Removes from this instance's artifact cache every file that no active, staged or previous version of any package names, except what a run in this process is reading. A file several versions or
    /// packages carry is one object in the cache, and it stays while any of them is kept.
    /// </summary>
    public async Task<ArtifactEviction> EvictAsync(CancellationToken ct = default)
    {
        var eviction = await _cache.EvictAsync(ArtifactKeep.Hashes(_publisher), ct).ConfigureAwait(false);
        if (eviction.Removed > 0)
            _options.Logger?.LogInformation("Removed {Removed} file(s), {Bytes} bytes, from the artifact cache that no kept version names.", eviction.Removed, eviction.RemovedBytes);
        return eviction;
    }

    /// <summary>The audit verb of a package version's shared folder removed once no channel serves the version.</summary>
    public const string UnshareVerb = "runner.package.unshare";

    // the versions kept at the last look (null before the first), and the versions whose shared folder is still to be removed
    private HashSet<(string Name, int Version)>? _keptBefore;
    private readonly HashSet<(string Name, int Version)> _toUnshare = [];

    /// <summary>
    /// Removes the shared folder of every package version that is no longer active, staged or previous in any channel, through <see cref="StagingOptions.Shares"/>, and writes an audit row
    /// for each one removed. The first look after the start asks for every such version (a share outlives the process that made it); later looks ask for the versions that left a channel since.
    /// A folder a run still reads is asked for again at the next look. Returns how many were removed.
    /// Design: docs/integrations.md#how-a-package-runs
    /// </summary>
    public async Task<int> UnshareAsync(CancellationToken ct = default)
    {
        if (_options.Shares is not { } shares) return 0;
        var kept = new HashSet<(string, int)>();
        foreach (var name in _publisher.Names(Kind))
            foreach (var head in _publisher.HeadsOf(Kind, name))
                foreach (var version in new[] { head.Active, head.Previous, head.Staged })
                    if (version is { } v) kept.Add((name, v));
        if (_keptBefore is null)
        {
            foreach (var name in _publisher.Names(Kind))
                foreach (var version in _store.Versions(Kind, name))
                    _toUnshare.Add((name, version.Version));
        }
        else
        {
            _toUnshare.UnionWith(_keptBefore);
        }
        _toUnshare.ExceptWith(kept);
        _keptBefore = kept;

        var removed = 0;
        foreach (var (name, version) in _toUnshare.ToList())
        {
            ct.ThrowIfCancellationRequested();
            var artifacts = _publisher.Artifacts(Kind, name, version);
            var path = SandboxFolderShares.PathOf(AuthorCodePolicy.PackageShares, artifacts.Select(a => (a.Path, a.Sha256)));
            SandboxUnshareAnswer answer;
            try
            {
                answer = await shares.UnshareAsync(path, ct).ConfigureAwait(false);
            }
            catch (SandboxRefusedException ex)
            {
                // recovery: a folder another account shared is not this Runner's to remove; it is not asked for again
                _options.Logger?.LogWarning("The shared folder {Path} of version {Version} of {Package} was not removed: {Message}", path, version, name, ex.Message);
                _toUnshare.Remove((name, version));
                continue;
            }
            if (answer.Outcome == SandboxUnshare.InUse) continue;
            _toUnshare.Remove((name, version));
            if (answer.Outcome != SandboxUnshare.Removed) continue;
            removed++;
            _options.Logger?.LogInformation("Removed the shared folder {Path} of version {Version} of {Package}, which no channel serves.", path, version, name);
            new AuditLog(_state, _options.AuditService).Record(new AuditEvent("service", _options.AuditService, UnshareVerb,
                TargetKind: "package", TargetId: name,
                Detail: System.Text.Json.JsonSerializer.Serialize(new { package = name, version, path, by = shares.Program })));
        }
        return removed;
    }

    /// <summary>One look: prepares what is staged and not yet prepared here, activates what every live instance has ready, and reports the versions this instance serves as active.</summary>
    public async Task<StagingPass> PassAsync(CancellationToken ct = default)
    {
        var prepared = new List<string>();
        var failed = new List<string>();
        var activated = new List<string>();
        if (_options.Instance() is not { } me) return new StagingPass(prepared, failed, activated);
        var live = _instances.LiveInstances(_options.Lease);
        if (live.All(l => l.Instance.Id != me)) return new StagingPass(prepared, failed, activated);   // not live yet: the group does not count it, and nothing here would be seen
        var id = me.ToString("D");
        var liveIds = live.Select(l => l.Instance.Id.ToString("D")).ToList();

        foreach (var name in _publisher.Names(Kind))
            foreach (var head in _publisher.HeadsOf(Kind, name))
            {
                ct.ThrowIfCancellationRequested();
                var mine = _publisher.Status.List(Kind, name, head.Channel).FirstOrDefault(s => s.Instance == id && !s.Gone);
                if (head.Staged is { } staged)
                {
                    if (mine is null || mine.Version != staged || mine.State is not (InstanceStates.Ready or InstanceStates.Failed))
                    {
                        if (await PrepareAsync(name, head, staged, id, live, ct).ConfigureAwait(false)) prepared.Add($"{name}/{head.Channel}@{staged}");
                        else failed.Add($"{name}/{head.Channel}@{staged}");
                    }

                    try
                    {
                        var outcome = await _activator.ActivateAsync(name, head.Channel, new ActivationRequest(ActivationMode.Automatic, $"runner:{id}", liveIds), ct).ConfigureAwait(false);
                        if (outcome.Activated) activated.Add($"{name}/{head.Channel}@{outcome.Version}");
                        else if (outcome.State is ActivationState.WaitingForRuns or ActivationState.LossesNotConfirmed)
                            _options.Logger?.LogDebug("{Message}", outcome.Message);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // recovery: one package that cannot be activated (a manifest that does not read, a migration that fails) does not stop the others
                        _options.Logger?.LogWarning(ex, "Version {Version} of {Package} on {Channel} was not activated: {Message}", staged, name, head.Channel, ex.Message);
                    }
                }
                else if (head.Active is { } active && (mine is null || mine.Version != active || mine.State != InstanceStates.Active) && !(mine is { State: InstanceStates.Failed } && mine.Version == active))
                {
                    _publisher.Status.Report(id, Kind, name, head.Channel, active, InstanceStates.Active);
                }
            }

        return new StagingPass(prepared, failed, activated);
    }

    /// <summary>Prepares one staged version here and reports the result. True when it is ready.</summary>
    private async Task<bool> PrepareAsync(string name, DefinitionHead head, int version, string id, IReadOnlyList<LiveInstance> live, CancellationToken ct)
    {
        var channel = head.Channel;
        _publisher.Status.Report(id, Kind, name, channel, version, InstanceStates.Preparing);
        try
        {
            var found = await CheckAsync(name, channel, head.Active, version, live, ct).ConfigureAwait(false);
            _publisher.Status.Report(id, Kind, name, channel, version, InstanceStates.Ready, note: found.Note, hasLosses: found.Losses.Count > 0);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // recovery: the failure is reported as this instance's state of the version
            var message = ex is StagingFailedException or ProgressMigrationException or PackageManifestException or ArtifactException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}";
            _options.Logger?.LogWarning("Version {Version} of {Package} on {Channel} failed staging on this instance: {Message}", version, name, channel, message);
            _publisher.Status.Report(id, Kind, name, channel, version, InstanceStates.Failed, message);
            return false;
        }
    }

    /// <summary>What a successful preparation found: the words for the status and the progress it would lose.</summary>
    public sealed record Found(string Note, IReadOnlyList<string> Losses);

    /// <summary>The checks of staging, in order; throws <see cref="StagingFailedException"/> (or the migration's exception) naming what is wrong.</summary>
    public async Task<Found> CheckAsync(string name, string channel, int? active, int version, IReadOnlyList<LiveInstance> live, CancellationToken ct)
    {
        var definition = _store.Get(Kind, name, version) ?? throw new StagingFailedException($"'{name}' has no version {version}.");

        // a version in a format this runner does not read is refused naming the kind, the name and both numbers (24a UC01)
        if (DefinitionFormat.Refusal(Kind, name, version, definition.Format, _publisher.FormatsOf(Kind), "this runner") is { } unreadable) throw new StagingFailedException(unreadable);

        // a signature that does not hold, or an unsigned version where signatures are required, is not prepared (plan 30 PB03)
        if (_options.Gate?.Invoke(definition) is { } unsigned) throw new StagingFailedException(unsigned);

        // the manifest again, as this runner reads it (R01's reader and validator)
        var load = PackageManifestReader.Load(definition.Content, $"{Kind}/{name}@{version}");
        if (!load.Ok) throw new StagingFailedException($"The manifest of version {version} does not validate on this runner: {string.Join(" ", load.Diagnostics.Where(d => d.Severity == DbDataKit.Config.Yaml.ConfigSeverity.Error).Select(d => d.ToString()))}");
        var manifest = load.Manifest!;

        // a connection slot with no binding in this channel can never be opened: the version does not become active, and the message names the slot and the channel (plan 28c E02)
        var bound = _publisher.Bindings(channel, Kind, name).Select(b => b.Slot).ToHashSet(StringComparer.Ordinal);
        foreach (var task in manifest.Tasks)
            if (task.Connections.Where(c => !bound.Contains(c.Name)).Select(c => $"'{c.Name}'").Distinct().ToList() is { Count: > 0 } unbound)
                throw new StagingFailedException($"Task '{task.Name}' needs the connection {(unbound.Count == 1 ? "slot" : "slots")} {string.Join(", ", unbound)} bound in channel '{channel}', and {(unbound.Count == 1 ? "it has" : "they have")} no binding there.");

        // compiled code depends on the contracts it was built against (plan 30 section 6.1)
        if (_options.Contracts?.Invoke(manifest) is { } contract)
            throw new StagingFailedException($"Version {version} of '{name}' cannot run on this runner: {contract}");

        // a runtime package built for another platform is ready without being fetched: this runner never extracts it (a runner of that platform does)
        var platform = _options.Platform ?? RuntimePlatforms.Current;
        if (manifest.IsRuntime && manifest.Platform != platform)
            return new Found($"runtime for {manifest.Platform}; this runner is {platform} and does not fetch it", []);

        // a package built for one platform (it carries native libraries for it) does not run on another: refused naming both, so the version never becomes active where it would fail at its first run
        if (!manifest.IsRuntime && manifest.Platform is { } built && built != platform)
            throw new StagingFailedException($"'{name}' {version} is built for {built}; this Runner is {platform}. Build it on a Workspace set to {platform}.");

        // a definition run by a runtime package (plan 28c E04): the runtime has to be active in this channel, built for this platform and in the range, and both views are prepared here
        if (manifest.Launch.Runtime is { } reference)
        {
            ResolvedRuntime runtime;
            try { runtime = RuntimeResolution.Resolve(_store, _publisher, reference, channel, $"{name}@{version}", platform); }
            catch (RuntimeUnavailableException ex) { throw new StagingFailedException($"Version {version} of '{name}' cannot be staged: {ex.Message}", ex); }
            try
            {
                using var runtimeView = await _cache.MaterializeAsync($"{runtime.Package}@{runtime.Version}", runtime.Content.Files, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new StagingFailedException($"The files of the runtime '{runtime.Package}' (version {runtime.RuntimeVersion}) could not be materialized here: {ex.Message}", ex);
            }
        }

        // a task that requires a label no live runner has can never run: the version does not become active, and the message names the label
        foreach (var task in manifest.Tasks)
            if (RoutingCheck.CanActivate(task.Requires, live) is { Count: > 0 } missing)
                throw new StagingFailedException($"Task '{task.Name}': {RoutingCheck.ActivationRefusal(name, version.ToString(CultureInfo.InvariantCulture), missing)}");

        // every file in the cache, every hash verified; the view is not kept (the objects are, and a run makes its own view)
        var files = _publisher.Artifacts(Kind, name, version).Select(a => new ArtifactFile(a.Path, a.Sha256, a.Size, a.MediaType, a.PayloadId)).ToList();
        try
        {
            using var view = await _cache.MaterializeAsync($"{name}@{version}", files, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new StagingFailedException($"The files of version {version} could not be materialized here: {ex.Message}", ex);
        }

        // the dry run of the progress migration, per task, against the progress stored now
        var previous = active is { } a ? PackageManifestReader.Load(_store.Get(Kind, name, a)?.Content ?? "", $"{Kind}/{name}@{a}").ThrowIfInvalid() : null;
        var losses = new List<string>();
        var changes = new List<string>();
        foreach (var task in manifest.Tasks.Select(t => t.Name).Union(previous?.Tasks.Select(t => t.Name) ?? [], StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var oldDeclaration = previous?.Tasks.FirstOrDefault(t => t.Name == task)?.Progress ?? ProgressDeclaration.Empty;
            var newDeclaration = manifest.Tasks.FirstOrDefault(t => t.Name == task)?.Progress ?? ProgressDeclaration.Empty;
            MigrationPlan plan;
            try { plan = ProgressMigration.DryRun(new ProgressStore(_state, TaskDeployments.FindProgressKeyOf(_state, new TaskRef(name, channel, task))), oldDeclaration, newDeclaration); }
            catch (ProgressMigrationException ex) { throw new StagingFailedException($"The progress of task '{task}' cannot be migrated to version {version}: {ex.Message}", ex); }
            losses.AddRange(plan.Losses.Select(l => $"{task}: {l.Target}: {l.Detail}"));
            changes.AddRange(plan.Steps.Where(s => !s.LosesProgress).Select(s => $"{task}: {s.Target}: {s.Detail}"));
        }

        var note = losses.Count > 0
            ? $"LOSSES: {string.Join("; ", losses)}" + (changes.Count > 0 ? $" | other changes: {string.Join("; ", changes)}" : "")
            : changes.Count > 0 ? $"migration: {string.Join("; ", changes)}" : "no change to the progress";
        return new Found(note, losses);
    }
}
