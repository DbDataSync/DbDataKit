using DbDataKit.Agents;
using DbDataKit.State;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

public sealed record McpClientBody(string? Name, string? Description = null);

public sealed record McpClientTokenBody(int? Days = null);

/// <summary>
/// The MCP clients an outside agent connects through. A person registers a client (a name and a description) and is its owner; a token issued for the client signs in as that person, through that client, as a
/// bearer token. Removing the client revokes its tokens at once. A person sees and changes their own clients; an administrator sees and removes everyone's. The agent data rules listed with a client are the
/// install policy's rules that can hold for a call through it: those whose <c>match</c> names no model provider, no model location and no kind of agent other than <c>outside</c>. A request signed in with an agent's token reaches none of this (the console's gate on such requests), so an agent cannot make
/// itself another token. <see cref="WhoAmI"/> answers any signed-in caller, an agent's token included.
/// Design: docs/agent-tools.md#mcp-clients
/// </summary>
[ApiController]
[Route("api/agents")]
public sealed class McpClientsController(ConsoleAgents agents, IUserAccounts users) : ControllerBase
{
    private string? PersonId => User.FindFirst(ConsoleHost.Auth.UserIdClaim)?.Value;

    private string PersonName => User.Identity?.Name ?? PersonId ?? "unknown";

    private bool IsAdmin => User.IsInRole(nameof(UserRole.Admin));

    private static readonly IActionResult NoPerson = new ObjectResult(new { error = "Sign in as a person to register an MCP client: its tokens sign in as you." }) { StatusCode = StatusCodes.Status403Forbidden };

    /// <summary>Who the request signs in as, and the MCP client when it came with a client's token.</summary>
    [HttpGet("whoami")]
    [Authorize(Policies.Viewer)]
    public IActionResult WhoAmI()
    {
        var client = AgentClientClaims.ClientOf(User);
        return Ok(new
        {
            person = PersonId,
            personName = PersonName,
            role = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value,
            connection = client is null ? "web" : "mcp-client",
            client,
            clientId = client is null ? null : User.FindFirst(AgentClientClaims.ClientId)?.Value,
        });
    }

    /// <summary>The person's MCP clients with their tokens and the rules they carry; <paramref name="all"/> lists everyone's to an administrator.</summary>
    [HttpGet("clients")]
    [Authorize(Policies.Viewer)]
    public IActionResult Clients([FromQuery] bool all = false)
    {
        if (PersonId is not { } person) return NoPerson;
        var rows = agents.Store.Clients(all && IsAdmin ? null : person);
        var rules = Rules();
        var tokens = rows.Select(r => r.Owner).Distinct(StringComparer.Ordinal).SelectMany(owner => agents.Store.Tokens(owner)).Where(t => t.Client is not null).ToLookup(t => t.Client!, StringComparer.Ordinal);
        return Ok(rows.Select(r => View(r, rules, tokens[r.Id])));
    }

    [HttpPost("clients")]
    [Authorize(Policies.Viewer)]
    public IActionResult Register([FromBody] McpClientBody body)
    {
        if (PersonId is not { } person) return NoPerson;
        McpClientRow? row;
        try { row = agents.Store.RegisterClient(person, body.Name ?? "", body.Description); }
        catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
        if (row is null) return Conflict(new { error = $"You already have an MCP client named '{body.Name?.Trim()}'. Issue it another token, or remove it first." });
        agents.Store.RecordAudit(null, null, "mcp-client-registered", person, "console", "1", "console", null, null, $"the MCP client '{row.Name}' was registered by its owner");
        return Ok(View(row, Rules(), []));
    }

    [HttpDelete("clients/{id}")]
    [Authorize(Policies.Viewer)]
    public IActionResult Remove(string id)
    {
        if (PersonId is not { } person) return NoPerson;
        var row = agents.Store.Client(id);
        if (row is null || !agents.Store.RemoveClient(id, IsAdmin ? null : person)) return NotFound(new { error = "You have no MCP client with that id." });
        agents.Store.RecordAudit(null, null, "mcp-client-removed", row.Owner, "console", "1", "console", null, null,
            $"the MCP client '{row.Name}' was removed{(row.Owner == person ? " by its owner" : $" by {PersonName}")} and its tokens revoked");
        return NoContent();
    }

    /// <summary>Issues a token for one of the person's own clients, shown once: it signs in as the person, through that client.</summary>
    [HttpPost("clients/{id}/tokens")]
    [Authorize(Policies.Viewer)]
    public IActionResult IssueToken(string id, [FromBody] McpClientTokenBody body)
    {
        if (PersonId is not { } person) return NoPerson;
        if (agents.Store.Client(id) is not { } client || client.Owner != person) return NotFound(new { error = "You have no MCP client with that id." });
        try
        {
            var (row, secret) = agents.Store.IssueToken(client.Id, body.Days is { } d ? TimeSpan.FromDays(d) : null);
            agents.Store.RecordAudit(null, null, "token-made", person, "console", "1", "console", null, null, $"a token was issued for the MCP client '{client.Name}'");
            return Ok(new { token = secret, user = person, client = client.Name, record = new { row.Id, row.Name, row.CreatedAt, row.ExpiresAt } });
        }
        catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>The rules that can hold for a call through an MCP client: none names a model provider or a model location, which hold for the built-in agent only, or the built-in agent itself.</summary>
    private IReadOnlyList<AgentDataRule> Rules() => agents.Policy(out _).DataRules.Where(r => r.Match.ModelProvider is null && r.Match.ModelLocation is null && r.Match.Agent is null or "outside").ToList();

    private object View(McpClientRow row, IReadOnlyList<AgentDataRule> rules, IEnumerable<AgentTokenRow> tokens)
    {
        var now = DateTimeOffset.UtcNow;
        return new
        {
            row.Id,
            row.Name,
            row.Description,
            owner = row.Owner,
            ownerName = users.Get(row.Owner)?.DisplayName ?? row.Owner,
            row.CreatedAt,
            rules = rules.Select(r => new { setting = r.Setting, match = r.Match.Yaml, channel = r.Match.Channel, r.Item, where = "agent-policy.yml" }),
            tokens = tokens.Select(t => new { t.Id, t.CreatedAt, t.ExpiresAt, t.RevokedAt, t.LastUsedAt, active = t.IsActiveAt(now) }),
        };
    }
}
