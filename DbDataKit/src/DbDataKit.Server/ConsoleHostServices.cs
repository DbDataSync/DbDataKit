using System.Text.Json.Nodes;
using DbDataKit.Secrets.Store;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

/// <summary>One service the host runs, as the posture page lists it.</summary>
/// <param name="Service">The service's short name (<c>runner</c>), or <c>state</c> for the state database the host starts.</param>
/// <param name="Image">The image the host's settings name for it, pinned by digest.</param>
/// <param name="Digest">The image's digest (<c>sha256:...</c>), the part of <paramref name="Image"/> after <c>@</c>; null when the image names none.</param>
/// <param name="Status">One word for the page: <c>running</c>, <c>starting</c>, <c>unhealthy</c>, <c>stopped</c>, <c>refused</c> (the host did not start
/// it, <paramref name="Problem"/> says why) or <c>not started</c>.</param>
/// <param name="ContainerState">The container's state as the host reports it (<c>running</c>, <c>exited</c>, ...), or null with no container.</param>
/// <param name="Health">The image's health check's last result, or null.</param>
/// <param name="Problem">Why the host did not start it, such as the host folder check that refused it, or null.</param>
/// <param name="Build">For a running service whose image no release the host holds attests, <c>unreleased &lt;service&gt; build</c>; else null.</param>
public sealed record HostServiceRow(string Service, string? Image, string? Digest, string Status, string? ContainerState, string? Health, string? Problem, string? Build = null);

/// <summary>What the host this console runs under runs; <paramref name="Problem"/> says why the list is empty when it could not be read.</summary>
/// <param name="UnderHost">Whether the console runs in a container the host service started (it was given the host's endpoint).</param>
/// <param name="Problem">Why the host's answer could not be read, or null.</param>
/// <param name="Services">Each service the host runs.</param>
/// <param name="Upgrade">Where the host's upgrades stand, or null when the host runs none or could not be asked (<paramref name="UpgradeProblem"/>).</param>
/// <param name="UpgradeProblem">Why the host could not be asked where its upgrades stand, or null.</param>
public sealed record HostServicesView(bool UnderHost, string? Problem, IReadOnlyList<HostServiceRow> Services, HostUpgradeView? Upgrade = null, string? UpgradeProblem = null);

/// <summary>Where the host's upgrades stand, as the posture page shows them.</summary>
/// <param name="Allowed">Whether the console may ask the host for an upgrade, a rollback or a finish.</param>
/// <param name="Why">Why it may not, such as a state database on an external server, or null.</param>
/// <param name="WayBack">The way back the host keeps of its last upgrade, or null when it keeps none.</param>
/// <param name="WayBackProblem">Why the host's record of its way back could not be read, or null.</param>
/// <param name="Running">The work the host runs now, or null.</param>
/// <param name="Last">The outcome of the last work the console asked for since the host started, or null.</param>
/// <param name="Release">The release the services run, with the commit it was built from, or null when no release the host holds names every image.</param>
/// <param name="Trust">Whom the host trusts a release of: the workflow and its refs, and the further commits the machine lists.</param>
public sealed record HostUpgradeView(bool Allowed, string? Why, HostWayBackView? WayBack, string? WayBackProblem, HostUpgradeWork? Running, HostUpgradeOutcome? Last,
    HostReleaseView? Release = null, HostTrustView? Trust = null);

/// <summary>A release the host runs: its version, the commit it was built from with the commit's page, and whether only a listed commit made the host trust it.</summary>
public sealed record HostReleaseView(string Version, string? Commit, string? CommitUrl, bool ByListedCommit);

/// <summary>A commit and its page on GitHub.</summary>
public sealed record HostCommitView(string Commit, string? CommitUrl);

/// <summary>Whom the host trusts a release of: the release workflow on its refs, in words, and the further commits the machine trusts from any ref.</summary>
public sealed record HostTrustView(string? Signer, IReadOnlyList<HostCommitView> Commits);

/// <summary>The way back of an upgrade: the release upgraded to and its commit, when, the state database's copy or snapshot, and each image that changed.</summary>
public sealed record HostWayBackView(string Release, DateTimeOffset Taken, string? State, IReadOnlyList<HostImageChange> Images, string? Commit = null, string? CommitUrl = null);

/// <summary>A service's image before the upgrade and after it.</summary>
public sealed record HostImageChange(string Service, string? Before, string? After);

/// <summary>Work the host runs: <paramref name="Action"/> is <c>release</c>, <c>rollback</c> or <c>finish</c>, for the release <paramref name="Version"/> and its commit.</summary>
public sealed record HostUpgradeWork(string Action, string Version, DateTimeOffset Since, string? Commit = null, string? CommitUrl = null);

/// <summary>
/// How the last work ended: <paramref name="Problem"/> is why it failed, or null when it went through; <paramref name="Note"/> is what the host says
/// of work that went through, such as why the state container kept its image.
/// </summary>
public sealed record HostUpgradeOutcome(string Action, string Version, DateTimeOffset Finished, string? Problem, string? Note = null, string? Commit = null, string? CommitUrl = null);

/// <summary>What the host accepted: the work, the release and its commit, and for an upgrade the services whose image changes.</summary>
public sealed record HostUpgradeAccepted(string Action, string Version, IReadOnlyList<HostImageChange> Changes, string? Commit = null);

/// <summary>An upgrade the posture page asks for: the release's version, such as <c>2026.12.20.900</c>.</summary>
public sealed record HostUpgradeRequest(string? Version);

/// <summary>
/// Reads what the host service runs through its endpoint in the console's container (the host API's call <c>health</c>, which tells the console's
/// container of every service), and where its upgrades stand; asks it for an upgrade, a rollback or a finish (the call <c>upgrade</c>, which only the
/// console's container may make). The host fetches and checks a release itself: the console names its version only. A console that runs outside a
/// host has no endpoint and says so.
/// Design: docs/host-service.md#upgrade-from-the-console
/// </summary>
/// <param name="endpoint">The host's endpoint (<c>DBDATAKIT_HOST_ENDPOINT</c>), or null when the console runs outside a host.</param>
/// <param name="wait">How long to wait for the endpoint to answer.</param>
public sealed class ConsoleHostServices(string? endpoint, TimeSpan wait)
{
    /// <summary>The reader for this process: the endpoint the host gave its container, if any.</summary>
    public static ConsoleHostServices FromEnvironment() =>
        new(Environment.GetEnvironmentVariable(HostApiProtocol.VariableName) is { Length: > 0 } e ? e : null, TimeSpan.FromSeconds(5));

    /// <summary>Asks the host; a host that cannot be reached, refuses the call or reports no health gives an empty list and the reason.</summary>
    public async Task<HostServicesView> ReadAsync(CancellationToken ct)
    {
        if (endpoint is null) return new HostServicesView(false, null, []);
        try
        {
            var services = await Task.Run(() => HostApiProtocol.GetHealth(endpoint, wait), ct);
            try
            {
                var upgrade = await Task.Run(() => HostApiProtocol.GetUpgrade(endpoint, wait), ct);
                return new HostServicesView(true, null, [.. services.Select(Row)], upgrade is null ? null : Upgrade(upgrade));
            }
            catch (Exception e) when (Unreachable(e))
            {
                return new HostServicesView(true, null, [.. services.Select(Row)], null, e.Message);
            }
        }
        catch (Exception e) when (Unreachable(e))
        {
            return new HostServicesView(true, e.Message, []);
        }
    }

    /// <summary>
    /// The links of the host this console runs under (its policy and renewal at the console, its vault node's cluster and snapshots), each as
    /// <c>GET /api/v1/links</c> answers one, with <c>peer</c> marked as the host's; the message is kept for an administrator only
    /// (<paramref name="withMessages"/>). None when the console runs outside a host or the host cannot be asked.
    /// Design: docs/vaults.md#the-clusters-health-in-monitoring
    /// </summary>
    public async Task<IReadOnlyList<JsonObject>> LinksAsync(bool withMessages, CancellationToken ct)
    {
        if (endpoint is null) return [];
        try
        {
            var health = await Task.Run(() => HostApiProtocol.GetHostHealth(endpoint, wait), ct);
            return [.. health.Links.Select(l =>
            {
                var link = (JsonObject)l.DeepClone();
                link["peer"] = $"host: {Text(l, "peer")}";
                if (!withMessages) link["message"] = null;
                return link;
            })];
        }
        catch (Exception e) when (Unreachable(e))
        {
            // recovery: a host that cannot be asked adds no links; the posture page says why it cannot be reached
            return [];
        }
    }

    /// <summary>
    /// Asks the host for <paramref name="action"/>: <c>release</c> with the release's <paramref name="version"/>, <c>rollback</c> or <c>finish</c>.
    /// Returns what the host accepted, or why it refused: no host, a release whose files do not match, a state database the host cannot keep the way
    /// back of, or work that runs already.
    /// </summary>
    public async Task<(HostUpgradeAccepted? Accepted, string? Refused)> AskAsync(string action, string? version, CancellationToken ct)
    {
        if (endpoint is null) return (null, "This console does not run under the host service, so there is no host to upgrade.");
        try
        {
            var accepted = await Task.Run(() => HostApiProtocol.AskUpgrade(endpoint, action, version, wait), ct);
            return (new HostUpgradeAccepted(Text(accepted, "action") ?? action, Text(accepted, "version") ?? version ?? "",
                [.. (accepted["changes"] as JsonArray ?? []).OfType<JsonObject>().Select(c => new HostImageChange(Text(c, "service") ?? "", Text(c, "from"), Text(c, "to")))], Text(accepted, "commit")), null);
        }
        catch (Exception e) when (Unreachable(e))
        {
            return (null, e.Message);
        }
    }

    /// <summary>The page's view of the host's answer on its upgrades.</summary>
    public static HostUpgradeView Upgrade(JsonObject answer)
    {
        HostWayBackView? wayBack = null;
        if (answer["wayBack"] is JsonObject back)
        {
            var before = Images(back["before"]);
            var after = Images(back["after"]);
            wayBack = new HostWayBackView(Text(back, "release") ?? "", When(back, "taken") ?? DateTimeOffset.MinValue, Text(back, "state"),
                [.. before.Keys.Union(after.Keys).Order(StringComparer.Ordinal)
                    .Where(s => before.GetValueOrDefault(s) != after.GetValueOrDefault(s))
                    .Select(s => new HostImageChange(s, before.GetValueOrDefault(s), after.GetValueOrDefault(s)))], Text(back, "commit"), Text(back, "commitUrl"));
        }
        var running = answer["running"] is JsonObject r
            ? new HostUpgradeWork(Text(r, "action") ?? "", Text(r, "version") ?? "", When(r, "since") ?? DateTimeOffset.MinValue, Text(r, "commit"), Text(r, "commitUrl")) : null;
        var last = answer["last"] is JsonObject l
            ? new HostUpgradeOutcome(Text(l, "action") ?? "", Text(l, "version") ?? "", When(l, "finished") ?? DateTimeOffset.MinValue, Text(l, "problem"), Text(l, "note"), Text(l, "commit"), Text(l, "commitUrl")) : null;
        var release = answer["release"] is JsonObject rel
            ? new HostReleaseView(Text(rel, "version") ?? "", Text(rel, "commit"), Text(rel, "commitUrl"), rel["byListedCommit"] is JsonValue b && b.TryGetValue<bool>(out var listed) && listed) : null;
        var trust = answer["trust"] is JsonObject t
            ? new HostTrustView(Text(t, "signer"), [.. (t["commits"] as JsonArray ?? []).OfType<JsonObject>().Select(c => new HostCommitView(Text(c, "commit") ?? "", Text(c, "commitUrl")))]) : null;
        return new HostUpgradeView(answer["allowed"] is JsonValue a && a.TryGetValue<bool>(out var allowed) && allowed, Text(answer, "why"), wayBack, Text(answer, "wayBackProblem"), running, last, release, trust);
    }

    private static bool Unreachable(Exception e) => e is IOException or InvalidOperationException or InvalidDataException or ArgumentException or System.Net.Sockets.SocketException;

    private static string? Text(JsonObject node, string name) => node[name] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;

    private static DateTimeOffset? When(JsonObject node, string name) =>
        DateTimeOffset.TryParse(Text(node, name), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var at) ? at : null;

    private static Dictionary<string, string?> Images(JsonNode? node) =>
        node is JsonObject images ? images.ToDictionary(p => p.Key, p => p.Value is JsonValue v && v.TryGetValue<string>(out var image) ? image : null, StringComparer.Ordinal) : [];

    /// <summary>The page's row for one service of the host's answer.</summary>
    public static HostServiceRow Row(HostServiceHealth s)
    {
        var at = s.Image?.IndexOf('@') ?? -1;
        var digest = at >= 0 ? s.Image![(at + 1)..] : null;
        var status = s.Problem is not null ? "refused"
            : s.State is null ? "not started"
            : s.State != "running" ? "stopped"
            : s.Health switch { "unhealthy" => "unhealthy", "starting" => "starting", _ => "running" };
        return new HostServiceRow(s.Service, s.Image, digest, status, s.State, s.Health, s.Problem, s.Build);
    }
}

/// <summary>
/// <c>GET api/host/services</c>: what the host service runs and where its upgrades stand, for the posture page. <c>POST api/host/upgrade</c> (the
/// release's version), <c>POST api/host/rollback</c> and <c>POST api/host/finish</c> ask the host for that work; an administrator's only. A refusal is
/// 409 with the host's reason.
/// </summary>
[ApiController]
[Route("api/host")]
public sealed class HostServicesController(ConsoleHostServices host) : ControllerBase
{
    [HttpGet("services")]
    [Authorize(Policies.Viewer)]
    public async Task<IActionResult> Services(CancellationToken ct) => Ok(await host.ReadAsync(ct));

    [HttpPost("upgrade")]
    [Authorize(Policies.Admin)]
    public async Task<IActionResult> Upgrade([FromBody] HostUpgradeRequest request, CancellationToken ct) => Answer(await host.AskAsync("release", request.Version?.Trim(), ct));

    [HttpPost("rollback")]
    [Authorize(Policies.Admin)]
    public async Task<IActionResult> Rollback(CancellationToken ct) => Answer(await host.AskAsync("rollback", null, ct));

    [HttpPost("finish")]
    [Authorize(Policies.Admin)]
    public async Task<IActionResult> Finish(CancellationToken ct) => Answer(await host.AskAsync("finish", null, ct));

    private IActionResult Answer((HostUpgradeAccepted? Accepted, string? Refused) answer) =>
        answer.Accepted is { } accepted ? Ok(accepted) : Conflict(new { error = answer.Refused });
}
