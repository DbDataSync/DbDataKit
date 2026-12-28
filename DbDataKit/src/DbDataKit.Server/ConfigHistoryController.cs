using DbDataKit.Config.Git;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

public sealed record ConfigCommitBody(string? Note = null);

/// <summary>
/// The history of the console's configuration files (<see cref="ConsoleConfigRepository"/>): each commit with its author, what it changed, the files
/// changed on the machine by hand, and undoing a commit. An administrator's, since the files are the install's configuration.
/// Design: DbDataKit/README.md#configuration-history
/// </summary>
[ApiController]
[Route("api/config")]
[Authorize(Policies.Admin)]
public sealed class ConfigHistoryController(ConsoleConfigRepository config, ConsoleConfigDistribution distribution, ConsoleInstances instances) : ControllerBase
{
    private static readonly IActionResult NotKept = new ObjectResult(new { error = "The console's directory could not be kept as a git repository; the console's log says why." }) { StatusCode = StatusCodes.Status503ServiceUnavailable };

    private ConfigActor Actor => ConsoleConfigRepository.Current ?? new ConfigActor(User.FindFirst(ConsoleHost.Auth.UserIdClaim)?.Value ?? "unknown", User.Identity?.Name ?? "unknown");

    /// <summary>The commits, newest first; <paramref name="path"/> narrows them to one file or folder (<c>connections/crm.yml</c>).</summary>
    [HttpGet("history")]
    public IActionResult History([FromQuery] string? path = null, [FromQuery] int limit = 50)
    {
        if (!config.Available) return NotKept;
        return Ok(config.History(path, Math.Clamp(limit, 1, 500)).Select(c => new { c.Sha, c.Message, author = c.AuthorName, authorId = AuthorId(c.AuthorEmail), at = c.WhenUtc }));
    }

    /// <summary>What one commit changed, file by file, with the text before and after.</summary>
    [HttpGet("commits/{sha}")]
    public IActionResult Commit(string sha)
    {
        if (!config.Available) return NotKept;
        try
        {
            return config.Diff(sha) is { } diff
                ? Ok(new { diff.Sha, diff.Message, changes = diff.Changes.Select(c => new { c.Path, kind = c.Kind.ToString().ToLowerInvariant(), c.Before, c.After }), diff.Truncated })
                : NotKept;
        }
        catch (GitCommitNotFoundException ex) { return NotFound(new { error = $"There is no commit {ex.Sha} in the console's configuration." }); }
    }

    /// <summary>The files changed on the machine that no commit has taken.</summary>
    [HttpGet("uncommitted")]
    public IActionResult Uncommitted()
    {
        if (!config.Available) return NotKept;
        return Ok(config.Uncommitted().Select(f => new { f.Path, kind = f.Kind.ToString().ToLowerInvariant() }));
    }

    /// <summary>Commits the changes made by hand in the administrator's name, with an optional note as the message.</summary>
    [HttpPost("uncommitted/commit")]
    public IActionResult CommitUncommitted([FromBody] ConfigCommitBody body)
    {
        if (!config.Available) return NotKept;
        var sha = config.CommitUncommitted(Actor, body.Note);
        return Ok(new { sha, committed = sha is not null });
    }

    /// <summary>Undoes one commit with a new commit in the administrator's name; refused, writing nothing, when a later commit changed the same lines.</summary>
    [HttpPost("commits/{sha}/revert")]
    public IActionResult Revert(string sha)
    {
        if (!config.Available) return NotKept;
        if (config.Uncommitted().Count > 0) return Conflict(new { error = "Commit or undo the changes made on the machine first: undoing a commit would mix them in." });
        try { return Ok(new { sha = config.Revert(sha, Actor) }); }
        catch (GitCommitNotFoundException ex) { return NotFound(new { error = $"There is no commit {ex.Sha} in the console's configuration." }); }
        catch (GitRevertConflictException ex) { return Conflict(new { error = ex.Message, paths = ex.Paths }); }
    }

    /// <summary>
    /// Where each server stands with its configuration folder (<c>servers/&lt;id&gt;/</c>): the newest commit of the folder, the commit it holds, whether
    /// it is behind, and why the last pass did not finish.
    /// </summary>
    [HttpGet("servers")]
    public IActionResult Servers() => Ok(distribution.Statuses().Select(View));

    /// <summary>Takes what one server changed and sends it its configuration folder now, instead of at the next pass.</summary>
    [HttpPost("servers/{server}/send")]
    public async Task<IActionResult> Send(string server, CancellationToken ct)
    {
        if (!config.Available) return NotKept;
        if (instances.Registry.Find(server) is not { } instance) return NotFound(new { error = $"No server '{server}' is registered." });
        await distribution.SyncAsync(instance, ct);
        return Ok(View(distribution.Statuses().Single(s => s.Server == instance.InstanceId)));
    }

    /// <summary>
    /// Ends what holds one server back by keeping one side (<c>?keep=server</c> or <c>?keep=console</c>): the server's changed files are taken over the
    /// console's, or the console's version of the folder is put in place over the server's (and its group's instances').
    /// </summary>
    [HttpPost("servers/{server}/resolve")]
    public async Task<IActionResult> Resolve(string server, [FromQuery] string? keep, CancellationToken ct)
    {
        if (!config.Available) return NotKept;
        if (instances.Registry.Find(server) is not { } instance) return NotFound(new { error = $"No server '{server}' is registered." });
        KeepSide? side = keep switch { "server" => KeepSide.Server, "console" => KeepSide.Console, _ => null };
        if (side is not { } chosen) return BadRequest(new { error = "Say which version to keep: keep=server or keep=console." });
        await distribution.ResolveAsync(instance, chosen, ct);
        return Ok(View(distribution.Statuses().Single(s => s.Server == instance.InstanceId)));
    }

    /// <summary>
    /// Gives a server that replaces a lost one (<c>?from=&lt;the lost server's instance id&gt;</c>, forgotten first) the lost server's configuration folder, committed in the
    /// administrator's name and sent at once. 409 names why when it is refused.
    /// </summary>
    [HttpPost("servers/{server}/replace")]
    public async Task<IActionResult> Replace(string server, [FromQuery] string? from, CancellationToken ct)
    {
        if (!config.Available) return NotKept;
        if (instances.Registry.Find(server) is not { } instance) return NotFound(new { error = $"No server '{server}' is registered." });
        if (string.IsNullOrWhiteSpace(from)) return BadRequest(new { error = "Name the server it replaces: from=<instance id>." });
        try { await distribution.ReplaceAsync(instance, from.Trim(), ct); }
        catch (ConfigReplaceException ex) { return Conflict(new { error = ex.Message }); }
        return Ok(View(distribution.Statuses().Single(s => s.Server == instance.InstanceId)));
    }

    private static object View(ServerConfigCopy s) => new
    {
        server = s.Server, name = s.Name, folder = ConsoleConfigDistribution.FolderOf(s.Server), expected = s.Expected, held = s.Held, receivedAt = s.ReceivedAt,
        keepsCopy = s.KeepsCopy, reachable = s.Reachable, behind = s.Behind, checkedAt = s.CheckedAt, taken = s.Taken, problem = s.Problem,
        block = s.Block is { } b ? new { kind = b.Kind, files = b.Files, held = b.Held, central = b.Central } : null,
        instances = (s.Instances ?? []).Select(i => new { name = i.Name, held = i.Commit, behind = s.KeepsCopy && i.Digest != s.ExpectedDigest, checkedAt = i.CheckedAt, problem = i.Problem }),
    };

    private static string AuthorId(string email) => email.EndsWith("@dbdatakit.console", StringComparison.Ordinal) ? email[..^"@dbdatakit.console".Length] : email;
}
