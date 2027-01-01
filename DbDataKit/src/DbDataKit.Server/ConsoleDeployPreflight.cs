using System.Text.Json.Nodes;
using DbDataKit.Deploy;
using DbDataKit.Monitoring;
using DbDataKit.Runner;
using DbDataKit.State;

namespace DbDataKit.Server;

/// <summary>What became of an activation the console asked for after a preflight: the HTTP status, a word for it (<c>activated</c>, <c>refused</c>, <c>waiting</c>, <c>already-served</c>), the version active now and the words.</summary>
public sealed record PreflightActivation(int Status, string State, int? Active, string Message);

/// <summary>
/// The preflight before a version is served in production (Design: docs/publishing.md#preflight-before-activation). A deploy that serves a Runner package in a production channel of the install's channels list, when the package declares the read-only manual task
/// <see cref="Preflight.TaskName"/>, stages the version held (the Runner does not activate it by itself), runs the preflight on that staged version as the person, reads its findings, and activates only when none is an error; an
/// error refuses the activation until the person confirms it, and the confirmation goes to the Runner with the activation, which keeps it in its record. A package that declares no preflight is served as before.
/// </summary>
public static class ConsoleDeployPreflight
{
    /// <summary>The audit verbs: the activation of a held version, and a person's confirmation of a preflight's errors.</summary>
    public const string ActivateVerb = "build.activate";
    public const string ConfirmVerb = "build.preflight.confirm";

    /// <summary>Whether a deploy is one a preflight comes before: a Runner package (a build's package or a Store model's), served at once, in a production channel of <paramref name="channels"/>.</summary>
    public static bool AskedFor(string? channel, bool serve, string product, string route, DbDataKit.Dialect.ReleaseChannelList channels) =>
        serve && product == DeployProducts.Runner && route is "package" or "model-package" && DbDataKit.Dialect.ReleaseChannelNames.IsProduction(channels, channel?.Trim());

    /// <summary>
    /// Whether a deploy stages a Runner package in a production channel without serving it (Build and stage). The Runner activates a staged version by itself once every instance has prepared it, so such a version is staged with a hold
    /// (<see cref="StagedHoldReason"/>): otherwise it would be served in prod moments later, without the preflight a deploy with <c>serve</c> runs.
    /// </summary>
    public static bool HoldsStaged(string? channel, bool serve, string product, string route, DbDataKit.Dialect.ReleaseChannelList channels) =>
        !serve && product == DeployProducts.Runner && route is "package" or "model-package" && DbDataKit.Dialect.ReleaseChannelNames.IsProduction(channels, channel?.Trim());

    /// <summary>What a version staged in the production <paramref name="channel"/> without serving it says on the Runner it waits for.</summary>
    public static string StagedHoldReason(RelayPerson person, string channel) => $"an administrator: {person.Name ?? person.Id} staged it in {channel} through the console without serving it";

    /// <summary>What a held version says on the Runner it waits for.</summary>
    public static string HoldReason(RelayPerson person) => $"its preflight, then activation through the console for {person.Name ?? person.Id}";

    /// <summary>The console's address of a run on the Runner's Runs screen.</summary>
    public static string RunLink(string runnerInstance, string runId) => $"/servers/{Uri.EscapeDataString(runnerInstance)}/runs?run={Uri.EscapeDataString(runId)}";

    /// <summary>The run read until it ends or <paramref name="wait"/> runs out; the newest reading (null while the Runner has not started it).</summary>
    public static async Task<JsonObject?> WaitAsync(RunnerCalls calls, string package, string channel, Guid run, TimeSpan wait, CancellationToken ct)
    {
        var until = DateTimeOffset.UtcNow + wait;
        JsonObject? last = null;
        while (true)
        {
            last = await calls.RunOfAsync(package, channel, run, Preflight.StepName, ct) ?? last;
            if (last?["finished"] is not null || DateTimeOffset.UtcNow >= until) return last;
            await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
        }
    }

    /// <summary>
    /// The preflight as the console reports it: the run and its link, whether it has ended, and its findings with the counts of errors and warnings. A run that ended without succeeding is an error finding of its own: what it would have
    /// found is not known.
    /// </summary>
    public static JsonObject Report(Guid run, JsonObject? read, string runnerInstance)
    {
        var findings = Preflight.Findings((read?["steps"] as JsonArray ?? []).Select(s => s?["result"])).ToList();
        var finished = read?["finished"] is not null;
        var outcome = (string?)read?["outcome"];
        if (finished && outcome != RunOutcomeNames.Succeeded)
            findings.Add(new PreflightFinding(Preflight.Error, $"The preflight run ended {outcome ?? "without an outcome"}{((string?)read?["failure"]?["message"] is { } m ? ": " + m : "")}; what it would have found is not known."));
        var id = run.ToString("D");
        return new JsonObject
        {
            ["run"] = id, ["link"] = RunLink(runnerInstance, id), ["state"] = finished ? "finished" : "running", ["outcome"] = outcome,
            ["errors"] = findings.Count(f => f.Severity == Preflight.Error), ["warnings"] = findings.Count(f => f.Severity == Preflight.Warning),
            ["findings"] = new JsonArray([.. findings.Select(f => (JsonNode?)new JsonObject { ["severity"] = f.Severity, ["message"] = f.Message, ["about"] = f.About })]),
        };
    }

    /// <summary>The errors of a report in words, at most three, for a refusal and for the Runner's record of a confirmation.</summary>
    public static string ErrorsInWords(JsonObject report)
    {
        var errors = (report["findings"] as JsonArray ?? []).OfType<JsonObject>().Where(f => (string?)f["severity"] == Preflight.Error).Select(f => ((string?)f["about"] is { Length: > 0 } about ? about + ": " : "") + (string?)f["message"]).ToList();
        return string.Join(" ", errors.Take(3)) + (errors.Count > 3 ? $" (and {errors.Count - 3} more)" : "");
    }

    /// <summary>
    /// Runs the preflight on <paramref name="version"/>, staged held in <paramref name="channel"/>, as the person, waits for it up to <paramref name="wait"/>, then activates it by <see cref="ActivateAsync"/>: what a deploy and a move into
    /// production both do after they stage a package that declares the preflight. A preflight the Runner does not start is a <see cref="DeployException"/>; the version stays staged and held.
    /// </summary>
    public static async Task<(JsonObject Report, PreflightActivation Activation)> RunThenActivateAsync(RunnerCalls calls, string runnerInstance, string package, string channel, int version, bool confirmed, RelayPerson person,
        TimeSpan wait, Action<string> step, CancellationToken ct)
    {
        var started = await calls.RunStagedTaskAsync(package, channel, version.ToString(System.Globalization.CultureInfo.InvariantCulture), Preflight.TaskName, null, person.Name ?? person.Id, step, ct);
        var run = Guid.Parse((string)started["run_id"]!);
        var report = Report(run, await WaitAsync(calls, package, channel, run, wait, ct), runnerInstance);
        report["declared"] = true;
        step((string?)report["state"] == "finished"
            ? $"The preflight (run {report["run"]}) found {report["errors"]} error(s) and {report["warnings"]} warning(s)."
            : $"The preflight (run {report["run"]}) has not ended after {wait.TotalSeconds:0} seconds.");
        return (report, await ActivateAsync(calls, package, channel, version, report, confirmed, person, ct));
    }

    /// <summary>
    /// Activates the held version after its preflight: refused while the run has not ended, and while it found an error the person has not confirmed; otherwise the Runner activates it with the reason (the confirmation, when there was
    /// one), which it keeps in its record of the activation.
    /// </summary>
    public static async Task<PreflightActivation> ActivateAsync(RunnerCalls calls, string package, string channel, int version, JsonObject report, bool confirmed, RelayPerson person, CancellationToken ct, TimeSpan? readyWait = null)
    {
        var who = person.Name ?? person.Id;
        var errors = (int?)report["errors"] ?? 0;
        if ((string?)report["state"] != "finished")
            return new(409, "waiting", null, $"The preflight of version {version} (run {report["run"]}) has not ended yet, so version {version} stays staged in {channel}. Activate it once the run has ended.");
        if (errors > 0 && !confirmed)
            return new(409, "refused", null, $"The preflight of version {version} found {errors} error{(errors == 1 ? "" : "s")}, so it was not activated in {channel}: {ErrorsInWords(report)} It stays staged. "
                + "To activate it anyway, confirm; the confirmation is kept in the Runner's record of the activation.");
        var reason = errors > 0
            ? $"{who} confirmed the activation through the console although preflight run {report["run"]} found {errors} error{(errors == 1 ? "" : "s")}: {ErrorsInWords(report)}"
            : $"preflight run {report["run"]} found no error ({report["warnings"]} warning(s)); activated through the console for {who}";
        return await ActivateHeldAsync(calls, package, channel, version, reason, ct, readyWait);
    }

    /// <summary>
    /// Activates the version staged held in <paramref name="channel"/> through the Runner's administrator call, which makes the Runner's own checks of an activation (the trial run a group requires before production, the progress a
    /// version loses); <paramref name="reason"/> is kept in the Runner's record of the activation. A Runner that is not ready everywhere yet is asked again until it is or <paramref name="readyWait"/> runs out.
    /// </summary>
    public static async Task<PreflightActivation> ActivateHeldAsync(RunnerCalls calls, string package, string channel, int version, string reason, CancellationToken ct, TimeSpan? readyWait = null)
    {
        // the Runner's instances prepare a staged version on their own pass; an activation asked before they are ready is asked again until they are, or the wait runs out
        var until = DateTimeOffset.UtcNow + (readyWait ?? TimeSpan.FromSeconds(30));
        while (true)
        {
            try
            {
                var active = await calls.ActivateAsync(package, channel, reason, ct);
                return active is null
                    ? new(202, "waiting", null, $"The Runner activates version {version} of {package} in {channel} once the runs in flight have ended.")
                    : new(200, "activated", active, $"Version {active} of {package} is active in {channel}.");
            }
            catch (DeployException ex) when (ex.Status == 404)
            {
                // nothing is staged: the same content was served already, or someone activated it first
                return new(200, "already-served", version, $"Nothing of {package} is staged in {channel} any more ({ex.Message}); version {version} was served already.");
            }
            catch (DeployException ex) when (ex.Code == RunnerRefusalCodes.NotReadyEverywhere && DateTimeOffset.UtcNow < until)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
            }
            catch (DeployException ex)
            {
                return new(ex.Status is >= 400 and < 600 ? ex.Status : 502, "refused-by-runner", null, $"{ex.Message} Version {version} stays staged in {channel}.");
            }
        }
    }
}
