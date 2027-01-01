using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Deploy;
using DbDataKit.Runner;
using DbDataKit.State;
using DbDataKit.Trust;
using DbDataKit.Web;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>
/// What a promotion did to the target channel: the promotion itself, and for a Runner package what became of the version there (<see cref="Activation"/>: <c>activated</c>, <c>already-served</c>, <c>waiting</c> for the preflight or for the
/// runs in flight, <c>held</c> when it was staged held on purpose, <c>staged</c> when the Runner activates it on its own, <c>none</c> for any other kind), the words for it, and the preflight's report when one ran.
/// </summary>
public sealed record ServedPromotion(ConsolePromotion Promotion, string Activation, string? Message, JsonObject? Preflight);

/// <summary>
/// A promotion that puts a Runner package in service the way a deploy does (Design: docs/publishing.md#promotion-into-production). Into a production channel of the install's channels list the version is staged held, the package's
/// <see cref="Preflight.TaskName"/> task runs on it when the package declares one, and the version is activated through the Runner's administrator call, which makes the Runner's own checks of an activation (the trial run the group
/// requires before production, the progress a version loses). A preflight error refuses the activation until the person confirms it; anything the Runner refuses leaves the version staged and held, and the refusal is the promotion's,
/// in the Runner's words. Any other kind, and any other channel, is promoted as <see cref="ConsolePromotions"/> promotes it.
/// </summary>
public sealed class ConsoleServedPromotions(ConsolePromotions promotions, ConsoleDeploys deploys, ConsoleInstances instances)
{
    /// <summary>The code of a promotion refused because the preflight found errors the person has not confirmed; the promotion again with the confirmation activates the version.</summary>
    public const string PreflightCode = "preflight";

    /// <summary>The Runner server a promotion of <paramref name="request"/> to <paramref name="to"/> puts a package on, or null when it is not a Runner package.</summary>
    private RegisteredInstance? RunnerOf(string to, PromoteRequest request) =>
        request.Kind == PackageManifest.DefinitionKind && instances.Registry.Find(to) is { Kind: SuiteKinds.Runner } runner ? runner : null;

    /// <summary>Whether a promotion of <paramref name="request"/> to <paramref name="to"/> puts a Runner package in a production channel of the install's channels list.</summary>
    public bool IntoProduction(string to, PromoteRequest request) =>
        RunnerOf(to, request) is not null && DbDataKit.Dialect.ReleaseChannelNames.IsProduction(deploys.ReleaseChannels, request.ToChannel);

    /// <summary>
    /// Promotes <paramref name="request"/> from <paramref name="from"/> to <paramref name="to"/> as <paramref name="person"/>. With <paramref name="untilServed"/> (a release's item) a Runner package is served, not staged, and the call
    /// returns once the version is active or the wait for it runs out (<c>waiting</c>). A refusal is a <see cref="DefinitionPromotionException"/>: code <see cref="PreflightCode"/> for unconfirmed preflight errors, otherwise the Runner's.
    /// </summary>
    public async Task<ServedPromotion> PromoteAsync(string from, string to, PromoteRequest request, RelayPerson person, CancellationToken ct, bool confirmEvaluation = false, bool confirmPreflight = false, bool untilServed = false)
    {
        var runner = RunnerOf(to, request);
        if (runner is null || !DbDataKit.Dialect.ReleaseChannelNames.IsProduction(deploys.ReleaseChannels, request.ToChannel))
        {
            // a Runner activates a staged version on its own pass, so a caller that waits for the version to serve asks for it served
            var plain = await promotions.PromoteAsync(from, to, runner is not null && untilServed ? request with { Mode = "serve" } : request, person, ct, confirmEvaluation);
            return new(plain, runner is null ? "none" : plain.Done.Mode == "serve" ? "activated" : "staged", null, null);
        }

        if (request.Mode == "stage" && !untilServed)
        {
            // staged without serving: held, or the Runner would serve it in production a moment later with nothing checked
            var held = await promotions.PromoteAsync(from, to, request with { Hold = request.Hold ?? ConsoleDeployPreflight.StagedHoldReason(person, request.ToChannel) }, person, ct, confirmEvaluation);
            return new(held, "held", $"Version {held.Done.TargetVersion} of {request.Name} is staged and held in {request.ToChannel}: an administrator activates it on the Runner, or a promotion that serves it runs its checks.", null);
        }

        var staged = await promotions.PromoteAsync(from, to, request with { Mode = "stage", Hold = ConsoleDeployPreflight.HoldReason(person) }, person, ct, confirmEvaluation);
        var version = staged.Done.TargetVersion;
        var target = promotions.LinkFor(to, person) ?? throw new DefinitionPromotionException($"No server '{to}' is registered.", 404, "not_found");
        var calls = new RunnerCalls(target, new DeployTarget(runner.Name, runner.Url.ToString().TrimEnd('/'), runner.InstanceId, DeployProducts.Runner));
        var steps = new List<string>();
        JsonObject? report = null;
        PreflightActivation activation;
        try
        {
            if (await ActiveAsync(target, request, ct) == version)
                activation = new(200, "already-served", version, $"Version {version} of {request.Name} is already active in {request.ToChannel}.");
            else if (await DeclaresPreflightAsync(from, person, request, staged.Done.SourceVersion, ct))
                (report, activation) = await ConsoleDeployPreflight.RunThenActivateAsync(calls, runner.InstanceId, request.Name, request.ToChannel, version, confirmPreflight, person, deploys.PreflightWait, steps.Add, ct);
            else
            {
                steps.Add($"The package declares no {Preflight.TaskName} task, so no preflight ran before it was activated in {request.ToChannel}.");
                activation = await ConsoleDeployPreflight.ActivateHeldAsync(calls, request.Name, request.ToChannel, version,
                    $"promoted through the console for {person.Name ?? person.Id}; the package declares no {Preflight.TaskName} task", ct);
            }
        }
        catch (DeployException ex)
        {
            throw new DefinitionPromotionException($"The preflight of version {version} of {request.Name} in {request.ToChannel} could not be started, so the version stays staged and held there: {ex.Message}", 409, "refused", ex);
        }

        // the Runner activates once the runs in flight have ended; a caller that waits for the version to serve waits for that too
        if (untilServed && activation is { Status: 202 })
        {
            var until = DateTimeOffset.UtcNow + deploys.PreflightWait;
            while (DateTimeOffset.UtcNow < until && await ActiveAsync(target, request, ct) != version) await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
            if (await ActiveAsync(target, request, ct) == version) activation = new(200, "activated", version, $"Version {version} of {request.Name} is active in {request.ToChannel}.");
        }

        var words = string.Join(" ", steps.Append(activation.Message));
        if (activation.State is "refused" or "refused-by-runner")
            throw new DefinitionPromotionException(words, activation.Status is >= 400 and < 600 ? activation.Status : 409, activation.State == "refused" ? PreflightCode : "refused");
        return new(staged, activation.State, words, report);
    }

    // the version the channel serves on the target, 0 when none
    private static async Task<int> ActiveAsync(IDefinitionsLink target, PromoteRequest request, CancellationToken ct)
    {
        using var response = await target.SendAsync(HttpMethod.Get, $"definitions/{Uri.EscapeDataString(request.Kind)}/{Uri.EscapeDataString(request.Name)}", null, ct);
        if (response.StatusCode == HttpStatusCode.NotFound || !response.IsSuccessStatusCode) return 0;
        var described = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
        var head = (described?["channels"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(c => (string?)c["channel"] == request.ToChannel);
        return head?["active"] is JsonValue active && active.TryGetValue<int>(out var number) ? number : 0;
    }

    // whether the package declares the preflight task, read from the version's manifest on the source (the target stores the same manifest)
    private async Task<bool> DeclaresPreflightAsync(string from, RelayPerson person, PromoteRequest request, int version, CancellationToken ct)
    {
        var source = promotions.LinkFor(from, person) ?? throw new DefinitionPromotionException($"No server '{from}' is registered.", 404, "not_found");
        using var response = await source.SendAsync(HttpMethod.Get, $"definitions/{Uri.EscapeDataString(request.Kind)}/{Uri.EscapeDataString(request.Name)}/versions/{version}", null, ct);
        if (!response.IsSuccessStatusCode)
            throw new DefinitionPromotionException($"{source.Name} did not answer version {version} of {request.Name} ({(int)response.StatusCode}), so whether it declares a {Preflight.TaskName} task is not known; the version stays staged and held in {request.ToChannel}.", 409, "refused");
        var load = PackageManifestReader.Load((string?)JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))?["manifest"] ?? "", "package.yaml");
        return load.Ok && load.Manifest!.Tasks.Any(t => t.Name == Preflight.TaskName);
    }
}
