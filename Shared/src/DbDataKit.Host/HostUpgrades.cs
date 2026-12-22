using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Host;

/// <summary>
/// The upgrades the console asks the host service for through its endpoint (the host API's call <c>upgrade</c>, which only the console's container
/// may make): an upgrade to a release named by its version, the rollback of the way back, or its finish, run by the host service itself while it
/// serves. The host fetches the release (<see cref="HostReleaseSource"/>) and checks it before it answers, so a release whose files do not match
/// is refused at once; then it answers that the work is accepted, since the work stops the console's own container. It pulls and checks the new images
/// while the services still run, then has <c>serve</c> stop its watch (<see cref="WatchToken"/>) and run the part that stops the services
/// (<see cref="RunWaitingAsync"/>): the same <see cref="HostUpgrade"/> as <c>dbdatakit upgrade</c>, with the lock <c>serve</c> holds. <c>serve</c> then
/// reads its settings again and starts each service from the images they name. One piece of work runs at a time, and its outcome is kept for the
/// call's status until the next one.
/// An external state server's way back needs an administrator's login, which the host keeps nowhere, so on such a server the host refuses the
/// console's request and names the command to run on the machine.
/// Design: docs/host-service.md#upgrade-from-the-console
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class HostUpgrades(HostSettings settings, string settingsPath, IServiceContainers platform, ILogger? log = null, TimeProvider? clock = null)
{
    private readonly ILogger log = log ?? NullLogger.Instance;
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly Lock gate = new();
    private Work? running;
    private Outcome? last;
    private (Func<CancellationToken, Task> Run, TaskCompletionSource Done)? waiting;
    private CancellationTokenSource? watch;

    /// <summary>The settings the host service runs with; <c>serve</c> sets them again once an upgrade or a rollback rewrote the file.</summary>
    public HostSettings Settings { get; set; } = settings;

    /// <summary>Ends the work when the host service stops.</summary>
    public CancellationToken Stopping { get; init; }

    /// <summary>
    /// Fetches and checks the release of a version for the settings given; by default from the settings' <see cref="HostSettings.Releases"/> into the
    /// host's folders (<see cref="HostReleaseSource.FetchAsync"/>). A test of the containers' round gives the release of the images it built.
    /// </summary>
    public Func<HostSettings, string, CancellationToken, Task<ReleaseImages>>? Fetch { get; init; }

    /// <summary>The trust the fetched release is checked against; the suite's by default.</summary>
    public ReleaseTrust? Trust { get; init; }

    /// <summary>The releases the host holds, for the status's release the services run; none when null.</summary>
    public HostAttestedImages? Releases { get; init; }

    /// <summary>The work that runs now, or null; a test waits for it.</summary>
    public Task Settled { get; private set; } = Task.CompletedTask;

    /// <summary>Whether work waits for <c>serve</c> to stop its watch and run it.</summary>
    public bool Waiting
    {
        get
        {
            lock (gate) return waiting is not null;
        }
    }

    /// <summary>
    /// The token <c>serve</c>'s watch runs until: it ends when the host stops, or when work needs the services stopped. <c>serve</c> then calls
    /// <see cref="RunWaitingAsync"/>.
    /// </summary>
    public CancellationToken WatchToken(CancellationToken stop)
    {
        lock (gate)
        {
            watch?.Dispose();
            watch = CancellationTokenSource.CreateLinkedTokenSource(stop);
            if (waiting is not null) watch.Cancel();
            return watch.Token;
        }
    }

    /// <summary>Runs the work that waits for the watch to stop, if any: the part of an upgrade or a rollback that stops the services. Returns whether it ran one.</summary>
    public async Task<bool> RunWaitingAsync(CancellationToken cancel)
    {
        (Func<CancellationToken, Task> Run, TaskCompletionSource Done)? taken;
        lock (gate)
        {
            taken = waiting;
            waiting = null;
        }
        if (taken is not { } work) return false;
        try
        {
            await work.Run(cancel);
            work.Done.TrySetResult();
        }
        catch (Exception e)
        {
            work.Done.TrySetException(e);
        }
        return true;
    }

    /// <summary>
    /// The answer to one <c>upgrade</c> request of the console's container: with no <c>action</c>, where upgrades stand; with <c>action</c>
    /// <c>release</c> and a <c>version</c>, an upgrade to that release; with <c>rollback</c> or <c>finish</c>, the way back used or dropped.
    /// </summary>
    public async Task<JsonObject> AnswerAsync(JsonObject request, CancellationToken cancel)
    {
        var action = request["action"] is JsonValue a && a.TryGetValue<string>(out var text) ? text : null;
        if (action is null) return new JsonObject { ["upgrade"] = Status() };
        if (action is not ("release" or "rollback" or "finish"))
            return Error($"the upgrade's action is release, rollback or finish, and the request names '{action}'");
        if (Refusal() is { } refused) return Error(refused);
        lock (gate)
        {
            if (running is { } now) return Error($"the host runs {Words(now.Action, now.Version)} since {now.Since:yyyy-MM-dd HH:mm} UTC; ask again once it has ended");
        }
        var current = Settings;
        var upgrade = new HostUpgrade(current, settingsPath, platform, log) { LockHeld = true };
        if (action == "release")
        {
            var version = request["version"] is JsonValue v && v.TryGetValue<string>(out var named) ? named : null;
            if (!HostReleaseSource.IsVersion(version)) return Error($"an upgrade names the release's version, like 2026.12.20.900, and the request names '{version}'");
            ReleaseImages release;
            try
            {
                release = await (Fetch ?? DefaultFetch)(current, version!, cancel);
            }
            catch (Exception e) when (e is HostSettingsException or IOException or UnauthorizedAccessException)
            {
                log.LogWarning("The console asked the host for an upgrade to release {Version}, which the host refused: {Problem}", version, e.Message);
                return Error(e.Message);
            }
            var changes = upgrade.Changes(release);
            if (changes.Count == 0 && release.Runtime == current.Runtime && !upgrade.EgressChanges(release) && !upgrade.StateChanges(release))
                return Error($"the services run the images of release {release.Version} already");
            string? kept = null;
            if (!Start("release", release.Version, release.Commit, ct => upgrade.CheckImagesAsync(release, ct), async ct => kept = (await upgrade.UpgradeAsync(release, null, ct)).StateKept, () => kept))
                return Error("the host runs another piece of work; ask again once it has ended");
            return new JsonObject
            {
                ["accepted"] = new JsonObject
                {
                    ["action"] = "release",
                    ["version"] = release.Version,
                    ["commit"] = release.Commit,
                    ["changes"] = new JsonArray([.. changes.Select(c => (JsonNode?)new JsonObject { ["service"] = c.Service, ["from"] = c.From, ["to"] = c.To })]),
                },
            };
        }
        HostRollbackRecord? record;
        try
        {
            record = upgrade.Pending();
        }
        catch (HostUpgradeException e)
        {
            return Error(e.Message);
        }
        if (record is null) return Error("the host keeps no way back of an upgrade");
        var started = action == "rollback"
            ? Start("rollback", record.Release, record.Commit, null, async ct => await upgrade.RollbackAsync(null, ct))
            : Start("finish", record.Release, record.Commit, async ct => await upgrade.FinishAsync(null, ct), null);
        if (!started) return Error("the host runs another piece of work; ask again once it has ended");
        return new JsonObject { ["accepted"] = new JsonObject { ["action"] = action, ["version"] = record.Release, ["commit"] = record.Commit } };
    }

    /// <summary>
    /// Where upgrades stand, as the call's status gives it: the release the services run and the commit it was built from, the further commits the
    /// machine trusts (<c>trust</c>), the way back the host keeps, the work that runs, the outcome of the last one, and whether the console may ask
    /// (<c>allowed</c>) or why not. Each commit comes with its page on GitHub.
    /// </summary>
    public JsonObject Status()
    {
        JsonNode? wayBack = null;
        string? problem = null;
        try
        {
            if (new HostUpgrade(Settings, settingsPath, platform).Pending() is { } record)
                wayBack = new JsonObject
                {
                    ["release"] = record.Release,
                    ["commit"] = record.Commit,
                    ["commitUrl"] = CommitUrl(record.Commit),
                    ["taken"] = record.Taken.ToString("O"),
                    ["before"] = Images(record.Before, record.BeforeState),
                    ["after"] = Images(record.After, record.AfterState),
                    ["state"] = record.Copy,
                };
        }
        catch (Exception e) when (e is HostUpgradeException or IOException or UnauthorizedAccessException)
        {
            problem = e.Message;
        }
        Work? now;
        Outcome? then;
        lock (gate) (now, then) = (running, last);
        var refused = Refusal();
        ReleaseImages? release = null;
        try
        {
            release = Releases?.Running(Settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogWarning(e, "The host could not read the releases it holds: {Problem}", e.Message);
        }
        var trust = TrustNow();
        return new JsonObject
        {
            ["release"] = release is null ? null : new JsonObject
            {
                ["version"] = release.Version,
                ["commit"] = release.Commit,
                ["commitUrl"] = CommitUrl(release.Commit),
                ["byListedCommit"] = release.ByListedCommit,
            },
            ["trust"] = new JsonObject
            {
                ["signer"] = trust.Signer.Describe(),
                ["commits"] = new JsonArray([.. trust.Commits.Select(c => (JsonNode?)new JsonObject { ["commit"] = c, ["commitUrl"] = CommitUrl(c) })]),
            },
            ["allowed"] = refused is null,
            ["why"] = refused,
            ["wayBack"] = wayBack,
            ["wayBackProblem"] = problem,
            ["running"] = now is null ? null : new JsonObject { ["action"] = now.Action, ["version"] = now.Version, ["commit"] = now.Commit, ["commitUrl"] = CommitUrl(now.Commit), ["since"] = now.Since.ToString("O") },
            ["last"] = then is null ? null : new JsonObject { ["action"] = then.Action, ["version"] = then.Version, ["commit"] = then.Commit, ["commitUrl"] = CommitUrl(then.Commit), ["finished"] = then.Finished.ToString("O"), ["problem"] = then.Problem, ["note"] = then.Note },
        };
    }

    // why the console may not ask for upgrades on this machine, or null
    private string? Refusal() => Settings.State switch
    {
        null => $"{settingsPath} names no state database (`state`), so the host keeps no way back of the services' state; change the images in the settings by hand",
        { Image: null } => $"the state database is on an external server, whose way back the host keeps through an administrator's login given on the machine; run `dbdatakit upgrade` there with --admin",
        _ => null,
    };

    // starts a piece of work: `before` runs while the services run, `stopped` with the watch stopped; false when one runs already
    // `note` reads what the work has to say once it went through, such as why the state container kept its image
    private bool Start(string action, string version, string commit, Func<CancellationToken, Task>? before, Func<CancellationToken, Task>? stopped, Func<string?>? note = null)
    {
        var work = new Work(action, version, commit, clock.GetUtcNow());
        lock (gate)
        {
            if (running is not null) return false;
            running = work;
        }
        log.LogInformation("The console asked the host for {Work}; the host starts it.", Words(action, version));
        Settled = Task.Run(async () =>
        {
            string? problem = null;
            try
            {
                if (before is not null) await before(Stopping);
                if (stopped is not null) await HandToServeAsync(stopped);
            }
            catch (Exception e) when (e is HostUpgradeException or HostSettingsException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                problem = e.Message;
                log.LogError(e, "The host could not run {Work}: {Problem}", Words(action, version), e.Message);
            }
            catch (OperationCanceledException e) when (Stopping.IsCancellationRequested)
            {
                problem = "the host service stopped before it ended";
                log.LogWarning(e, "The host service stopped before {Work} ended.", Words(action, version));
            }
            if (problem is null) log.LogInformation("The host ran {Work}.", Words(action, version));
            lock (gate)
            {
                running = null;
                last = new Outcome(action, version, commit, clock.GetUtcNow(), problem, problem is null ? note?.Invoke() : null);
                if (last.Note is { } said) log.LogWarning("{Note}", said);
            }
        });
        return true;
    }

    /// <summary>
    /// Runs a handover to another host image (<see cref="HostHandover"/>) with <c>serve</c>'s watch stopped, as one piece of work: no upgrade, rollback
    /// or other handover runs meanwhile. Returns how it ended; a refused handover leaves <c>serve</c> to read its settings again and start the services.
    /// </summary>
    public async Task<HostHandoverResult> HandOverAsync(string image, Func<CancellationToken, Task<HostHandoverResult>> stopped)
    {
        var work = new Work("handover", image, "", clock.GetUtcNow());
        lock (gate)
        {
            if (running is { } now) throw new HostUpgradeException($"The host runs {Words(now.Action, now.Version)} since {now.Since:yyyy-MM-dd HH:mm} UTC; ask again once it has ended.");
            running = work;
        }
        try
        {
            HostHandoverResult? result = null;
            await HandToServeAsync(async ct => result = await stopped(ct));
            return result!;
        }
        finally
        {
            lock (gate) running = null;
        }
    }

    // hands the part that stops the services to serve, which stops its watch, runs it and reads its settings again
    private async Task HandToServeAsync(Func<CancellationToken, Task> stopped)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            waiting = (stopped, done);
            watch?.Cancel();
        }
        await done.Task.WaitAsync(Stopping);
    }

    private Task<ReleaseImages> DefaultFetch(HostSettings current, string version, CancellationToken cancel) =>
        new HostReleaseSource(current.Releases, current.Folders, trust: (Trust ?? ReleaseTrust.Suite).For(current)).FetchAsync(version, cancel);

    // the trust with the commits the settings list now
    private ReleaseTrust TrustNow() => (Trust ?? ReleaseTrust.Suite).For(Settings);

    private string? CommitUrl(string? commit) => commit is null ? null : (Trust ?? ReleaseTrust.Suite).Signer.CommitUrl(commit);

    private static string Words(string action, string version) => action switch
    {
        "release" => $"the upgrade to release {version}",
        "rollback" => $"the rollback of the upgrade to release {version}",
        "handover" => $"the handover to the host image {version}",
        _ => $"the finish of the upgrade to release {version}",
    };

    // the services' images, and the state container's as `state` when the host starts one
    private static JsonObject Images(IReadOnlyDictionary<string, string> images, string? state)
    {
        var node = new JsonObject([.. images.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))]);
        if (state is not null) node[HostStateServer.Service] = state;
        return node;
    }

    private static JsonObject Error(string why) => new() { ["error"] = why };

    private sealed record Work(string Action, string Version, string Commit, DateTimeOffset Since);

    private sealed record Outcome(string Action, string Version, string Commit, DateTimeOffset Finished, string? Problem, string? Note);
}
