using System.Text.Json.Nodes;
using DbDataKit.Sandbox;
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
/// The machine's own <c>dbdatakit upgrade</c>, <c>upgrade rollback</c> and <c>upgrade finish</c>, run in the host's container, reach the same work through
/// the host's control socket (<see cref="AskAsync"/>), with the administrator's login when they name one. A host in its own container moves to the
/// release's host image by a handover (<see cref="Handover"/>), with the upgrade as the handover's work, and a rollback hands it back to the image
/// of before; a host started by hand upgrades its services in place.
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

    /// <summary>The container of the host when it runs from its image (<see cref="HostContainerSelf.Name"/>); null for a host started by hand.</summary>
    public string? Self { get; init; }

    /// <summary>
    /// Hands the host over to another host image with the work given, run by <c>serve</c> with its watch stopped (<see cref="HostHandover.RunAsync"/>);
    /// null for a host started by hand, which upgrades its services in place and keeps its program.
    /// </summary>
    public Func<HandoverRequest, CancellationToken, Task<HostHandoverResult>>? Handover { get; init; }

    /// <summary>Told when a handover went through: the next host runs the services, and this host's container is removed.</summary>
    public Action<HostHandoverResult>? HandedOver { get; init; }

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
                // recovery: the refusal is the console's answer
                log.LogWarning(e, "The console asked the host for an upgrade to release {Version}, which the host refused: {Problem}", version, e.Message);
                return Error(e.Message);
            }
            if (Older(release.Version, current) is { } older)
            {
                log.LogWarning("The console asked the host for an upgrade to release {Version}, which the host refused: {Problem}", release.Version, older);
                return Error(older);
            }
            var changes = upgrade.Changes(release);
            if (changes.Count == 0 && release.Runtime == current.Runtime && !upgrade.EgressChanges(release) && !upgrade.StateChanges(release) && await HostTargetAsync(release.Host, cancel) is null)
                return Error($"the services run the images of release {release.Version} already");
            string? kept = null;
            void Say(string text) => log.LogInformation("{Step}", text);
            if (Begin("release", release.Version, release.Commit, ct => CheckReleaseAsync(upgrade, release, ct), async ct => kept = await ReleaseStoppedAsync(release, null, Say, ct), () => kept) is null)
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
            ? Begin("rollback", record.Release, record.Commit, null, ct => RollbackStoppedAsync(null, text => log.LogInformation("{Step}", text), ct))
            : Begin("finish", record.Release, record.Commit, async ct => await upgrade.FinishAsync(null, ct), null);
        if (started is null) return Error("the host runs another piece of work; ask again once it has ended");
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
        lock (gate)
        {
            last ??= Outcome.TakeLeft(Settings.Folders, log);
            (now, then) = (running, last);
        }
        var refused = Refusal();
        ReleaseImages? release = null;
        try
        {
            release = Releases?.Running(Settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // recovery: the host works on without the list of releases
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

    // why the console may not take the host to a release: it is older than the one the services run; null when it is not, or no held release is theirs
    private string? Older(string version, HostSettings current)
    {
        if (Releases?.NewestInUse(current) is not { } now || !DbDataKit.Update.ReleaseVersion.TryParse(version, out var asked)
            || !DbDataKit.Update.ReleaseVersion.TryParse(now.Version, out var held) || asked >= held) return null;
        return $"release {version} is older than release {now.Version}, which the services run, and the host takes no older release from the console. `dbdatakit upgrade rollback` undoes an upgrade while its way back is kept; on the machine, `dbdatakit upgrade` takes the release an administrator names.";
    }

    // why the console may not ask for upgrades on this machine, or null
    private string? Refusal() => Settings.State switch
    {
        null => $"{settingsPath} names no state database (`state`), so the host keeps no way back of the services' state; change the images in the settings by hand",
        { Image: null } => $"the state database is on an external server, whose way back the host keeps through an administrator's login given on the machine; run `dbdatakit upgrade` there with --admin",
        _ => null,
    };

    // starts a piece of work: `before` runs while the services run, `stopped` with the watch stopped; null when one runs already, else the work,
    // which ends once its outcome is kept. `note` reads what the work has to say once it went through, such as why the state container kept its image
    private Task? Begin(string action, string version, string commit, Func<CancellationToken, Task>? before, Func<CancellationToken, Task>? stopped, Func<string?>? note = null)
    {
        var work = new Work(action, version, commit, clock.GetUtcNow());
        lock (gate)
        {
            if (running is not null) return null;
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
            // recovery: the work's problem is recorded and answered
            catch (Exception e) when (e is HostUpgradeException or HostSettingsException or IOException or UnauthorizedAccessException or InvalidOperationException
                or ContainerPlatformUnavailableException)
            {
                problem = e.Message;
                log.LogError(e, "The host could not run {Work}: {Problem}", Words(action, version), e.Message);
            }
            catch (OperationCanceledException e) when (Stopping.IsCancellationRequested)
            {
                // recovery: the work's problem is recorded and answered
                problem = "the host service stopped before it ended";
                log.LogWarning(e, "The host service stopped before {Work} ended.", Words(action, version));
            }
            if (problem is null) log.LogInformation("The host ran {Work}.", Words(action, version));
            lock (gate)
            {
                running = null;
                last = new Outcome(action, version, commit, clock.GetUtcNow(), problem, problem is null ? note?.Invoke() : null) { HandedOver = handedOver };
                if (last.Note is { } said) log.LogWarning("{Note}", said);
                // the next host answers the console from now on: it reads how the work ended from the host's folders
                if (handedOver) last.Leave(Settings.Folders, log);
                handedOver = false;
            }
        });
        return Settled;
    }

    private bool handedOver;

    /// <summary>
    /// The machine's own commands, run in the host's container, through the host's control socket: <c>{"upgrade":{"images":&lt;path&gt;}}</c> upgrades to
    /// the release whose <c>images.json</c> the path names (the host checks it against the trust and the machine's listed commits), <c>{"rollback":{}}</c>
    /// goes back and <c>{"finish":{}}</c> drops the way back, each with <c>"admin":{"login","password"}</c> for an external state server's way back, and
    /// <c>{"reload":{}}</c> has <c>serve</c> read its settings again and start the services from them, as a join that changed them asks. The answer is
    /// <c>{"ok":true|false,"message":...,"handedOver":true|false}</c>; each step goes to <paramref name="progress"/> while the work runs.
    /// </summary>
    public async Task<JsonObject> AskAsync(JsonObject request, Action<string> progress, CancellationToken cancel)
    {
        void Say(string text)
        {
            log.LogInformation("{Step}", text);
            progress(text);
        }
        var admin = (request.FirstOrDefault().Value as JsonObject)?["admin"] is JsonObject given
            && given["login"] is JsonValue l && l.TryGetValue<string>(out var login) && given["password"] is JsonValue w && w.TryGetValue<string>(out var password)
            ? new HostAdminLogin(login, password) : null;
        var current = Settings;
        var upgrade = new HostUpgrade(current, settingsPath, platform, log) { LockHeld = true };
        Task? work;
        string? kept = null;
        string done;
        if (request["reload"] is JsonObject)
        {
            work = Begin("reload", "", "", null, _ => Task.CompletedTask);
            done = $"The host read {settingsPath} again and starts the services from it.";
        }
        else if (request["upgrade"] is JsonObject asked)
        {
            if (current.State is null) return Answer(false, $"{settingsPath} names no state database (`state`), so the host keeps no way back of the services' state; change the images in the settings by hand");
            if (asked["images"] is not JsonValue named || !named.TryGetValue<string>(out var images)) return Answer(false, "the upgrade names no images.json");
            ReleaseImages release;
            try
            {
                release = HostRelease.Read(images, TrustNow());
                HostAttestedImages.Keep(images, release, current);
            }
            catch (Exception e) when (e is HostSettingsException or IOException or UnauthorizedAccessException)
            {
                log.LogWarning(e, "The host could not upgrade to the release of {Images}: {Problem}", images, e.Message);
                return Answer(false, e.Message);
            }
            if (upgrade.Changes(release).Count == 0 && release.Runtime == current.Runtime && !upgrade.EgressChanges(release) && !upgrade.StateChanges(release)
                && await HostTargetAsync(release.Host, cancel) is null)
                return Answer(true, $"The services in {settingsPath} run the images of release {release.Version} already; nothing changed.");
            work = Begin("release", release.Version, release.Commit, ct => CheckReleaseAsync(upgrade, release, ct), async ct => kept = await ReleaseStoppedAsync(release, admin, Say, ct), () => kept);
            done = $"Upgraded the services in {settingsPath} to the images of release {release.Version} (commit {release.Commit}), with a way back. Each service's new image migrates the state at its first start. " +
                "`dbdatakit upgrade rollback` goes back to the images, the state and the host folders of before; `dbdatakit upgrade finish` keeps the upgrade and drops the way back.";
        }
        else if (request["finish"] is JsonObject)
        {
            HostRollbackRecord record;
            try
            {
                record = upgrade.Pending() ?? throw new HostUpgradeException("There is no way back to drop: the host keeps no way back of an upgrade.");
            }
            catch (HostUpgradeException e)
            {
                return Answer(false, e.Message);
            }
            work = Begin("finish", record.Release, record.Commit, async ct => await upgrade.FinishAsync(admin, ct), null);
            done = $"Kept the upgrade to release {record.Release}: the way back ({record.Copy} and the copies of the host folders) is dropped.";
        }
        else if (request["rollback"] is JsonObject)
        {
            HostRollbackRecord record;
            try
            {
                record = upgrade.Pending() ?? throw new HostUpgradeException("There is no upgrade to roll back: the host keeps no way back of an upgrade.");
            }
            catch (HostUpgradeException e)
            {
                return Answer(false, e.Message);
            }
            work = Begin("rollback", record.Release, record.Commit, null, ct => RollbackStoppedAsync(admin, Say, ct));
            done = $"Rolled back the upgrade to release {record.Release}: the state database {record.Database} and the host folders are as they were before it, and {settingsPath} names the images the services ran then.";
        }
        else return Answer(false, "the request names no upgrade, rollback, finish or reload");
        if (work is null)
        {
            Work? now;
            lock (gate) now = running;
            return Answer(false, now is null ? "the host runs another piece of work; ask again once it has ended" : $"the host runs {Words(now.Action, now.Version)} since {now.Since:yyyy-MM-dd HH:mm} UTC; ask again once it has ended");
        }
        await work;
        Outcome? outcome;
        lock (gate) outcome = last;
        if (outcome?.Problem is { } problem) return Answer(false, problem);
        if (outcome?.Note is { } note) progress(note);
        return Answer(true, done, outcome?.HandedOver == true);

        static JsonObject Answer(bool ok, string message, bool handedOver = false) => new() { ["ok"] = ok, ["message"] = message, ["handedOver"] = handedOver };
    }

    // the images of the release, and its host image when the host moves to it, pulled and checked while the services still run
    private async Task CheckReleaseAsync(HostUpgrade upgrade, ReleaseImages release, CancellationToken cancel)
    {
        await upgrade.CheckImagesAsync(release, cancel);
        if (Handover is null || release.Host is not { } host) return;
        if (await HostRelease.CheckImageAsync(platform, host, release.Attested, cancel) is { } problem)
            throw new HostUpgradeException($"The host image of release {release.Version} does not match what it names, so the host upgrades nothing: {problem}.");
    }

    // the host image the host runs and the one it moves to, or null when it stays: a host started by hand, a release that names no host image, or the
    // image the host runs already
    private async Task<(string Before, string After)?> HostTargetAsync(string? image, CancellationToken cancel)
    {
        if (Handover is null || Self is null || image is null) return null;
        var own = await OwnImageAsync(cancel);
        if (await platform.ImageAsync(image, cancel) is { } held && held.Id == own) return null;
        return (own, image);
    }

    private async Task<string> OwnImageAsync(CancellationToken cancel) =>
        (await platform.FindAsync(Self!, cancel))?.ImageId ?? throw new HostUpgradeException($"The platform does not say which image the host's container {Self} runs, so the host hands nothing over.");

    // the part of an upgrade to a release that runs with the services stopped: in place, or as the work of a handover to the release's host image
    private async Task<string?> ReleaseStoppedAsync(ReleaseImages release, HostAdminLogin? admin, Action<string> say, CancellationToken cancel)
    {
        var move = await HostTargetAsync(release.Host, cancel);
        var upgrade = new HostUpgrade(Settings, settingsPath, platform, log) { LockHeld = true, HostMove = move };
        if (move is not { } target)
        {
            var result = await upgrade.UpgradeAsync(release, admin, cancel);
            Report(result, say);
            return result.StateKept;
        }
        HostUpgradeResult? kept = null;
        var handed = await Handover!(new HandoverRequest(target.After, say, new HandoverWork(
            async (s, ct) =>
            {
                kept = await upgrade.UpgradeAsync(release, admin, ct);
                Report(kept, s);
            },
            async (s, ct) =>
            {
                // the settings name the release's images now, so the rollback reads them again
                var written = new HostUpgrade(HostSettingsFile.Load(settingsPath), settingsPath, platform, log) { LockHeld = true };
                if (written.Pending() is null) return;
                s($"The host rolls the upgrade to release {release.Version} back.");
                await written.RollbackAsync(admin, ct);
            })), cancel);
        if (!handed.HandedOver) throw new HostUpgradeException($"{handed.Message} The upgrade to release {release.Version} is rolled back.");
        lock (gate) handedOver = true;
        HandedOver?.Invoke(handed);
        return kept?.StateKept;
    }

    // a rollback with the services stopped: in place, or as the work of a handover back to the host image of before the upgrade
    private async Task RollbackStoppedAsync(HostAdminLogin? admin, Action<string> say, CancellationToken cancel)
    {
        var upgrade = new HostUpgrade(Settings, settingsPath, platform, log) { LockHeld = true };
        var record = upgrade.Pending() ?? throw new HostUpgradeException("There is no upgrade to roll back: the host keeps no way back of an upgrade.");
        var back = Handover is not null && Self is not null && record.BeforeHost is { } before && before != await OwnImageAsync(cancel) ? before : null;
        if (back is null)
        {
            await upgrade.RollbackAsync(admin, cancel);
            say($"The host rolled the upgrade to release {record.Release} back: the state database and the host folders are as they were before it.");
            return;
        }
        var handed = await Handover!(new HandoverRequest(back, say, new HandoverWork(
            async (s, ct) =>
            {
                await upgrade.RollbackAsync(admin, ct);
                s($"The host rolled the upgrade to release {record.Release} back: the state database and the host folders are as they were before it. The host image of before, {back}, takes over.");
            },
            (s, _) =>
            {
                s("The services stay on their images of before the upgrade, run by this host.");
                return Task.CompletedTask;
            })), cancel);
        if (!handed.HandedOver)
            throw new HostUpgradeException($"The services run their images of before the upgrade on their state of before, and the host image of before did not take over: {handed.Message}");
        lock (gate) handedOver = true;
        HandedOver?.Invoke(handed);
    }

    private static void Report(HostUpgradeResult result, Action<string> say)
    {
        foreach (var (service, from, to) in result.Changes) say($"{service,-10} {from} -> {to}");
        if (result.StateKept is { } stays) say(stays);
    }

    /// <summary>
    /// Runs a handover to another host image (<see cref="HostHandover"/>) with no release, as <c>dbdatakit container handover</c> asks, with
    /// <c>serve</c>'s watch stopped, as one piece of work: no upgrade, rollback or other handover runs meanwhile. Returns how it ended; a refused
    /// handover leaves <c>serve</c> to read its settings again and start the services.
    /// </summary>
    public async Task<HostHandoverResult> HandOverAsync(string image, TimeSpan limit, Action<string> progress)
    {
        if (Handover is null) throw new HostUpgradeException("The host runs from its program, not from its image, so it hands nothing over.");
        var work = new Work("handover", image, "", clock.GetUtcNow());
        lock (gate)
        {
            if (running is { } now) throw new HostUpgradeException($"The host runs {Words(now.Action, now.Version)} since {now.Since:yyyy-MM-dd HH:mm} UTC; ask again once it has ended.");
            running = work;
        }
        try
        {
            HostHandoverResult? result = null;
            // serve reads whether the host handed over as soon as the work returns, so it is told within the work
            await HandToServeAsync(async ct =>
            {
                result = await Handover(new HandoverRequest(image, progress, null) { Limit = limit }, ct);
                if (result.HandedOver) HandedOver?.Invoke(result);
            });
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
        "reload" => "reading the settings again",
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

    private sealed record Outcome(string Action, string Version, string Commit, DateTimeOffset Finished, string? Problem, string? Note)
    {
        /// <summary>Whether the work handed the host over to another host image.</summary>
        public bool HandedOver { get; init; }

        private static string PathIn(string folders) => Path.Combine(HostContainerRecord.FolderIn(folders), "last-work.json");

        // the outcome a host that handed over leaves for the next one, readable by root alone
        public void Leave(string folders, ILogger log)
        {
            try
            {
                var path = PathIn(folders);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var node = new JsonObject { ["action"] = Action, ["version"] = Version, ["commit"] = Commit, ["finished"] = Finished.ToString("O"), ["problem"] = Problem, ["note"] = Note };
                File.WriteAllText(path + ".new", node.ToJsonString());
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path + ".new", UnixFileMode.UserRead | UnixFileMode.UserWrite);
                File.Move(path + ".new", path, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // recovery: the next host does not learn how the work ended
                log.LogWarning(e, "The host could not leave how its work ended for the next host: {Problem}", e.Message);
            }
        }

        // the outcome a host that handed over left, once: it is removed as it is read
        public static Outcome? TakeLeft(string folders, ILogger log)
        {
            var path = PathIn(folders);
            try
            {
                if (!File.Exists(path)) return null;
                var node = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
                File.Delete(path);
                string? Text(string name) => node?[name] is JsonValue v && v.TryGetValue<string>(out var t) ? t : null;
                return node is null || Text("finished") is not { } finished ? null
                    : new Outcome(Text("action") ?? "", Text("version") ?? "", Text("commit") ?? "", DateTimeOffset.Parse(finished, System.Globalization.CultureInfo.InvariantCulture),
                        Text("problem"), Text("note")) { HandedOver = true };
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or FormatException)
            {
                // recovery: the host starts without what the host before it left
                log.LogWarning(e, "The host could not read how the host before it ended its work: {Problem}", e.Message);
                return null;
            }
        }
    }
}
