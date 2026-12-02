using DbDataKit.Agents;
using DbDataKit.State;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

public sealed record McpClientBody(string? Name, string? Description = null, string? Connection = null);

public sealed record McpClientTokenBody(int? Days = null);

/// <summary>
/// The MCP clients an outside agent connects through. A person registers a client (a name, a description and the external model connection it connects through, one of those available to the person) and is
/// its owner; a token issued for the client signs in as that person, through that client, as a bearer token. With no external model connection, no client can be registered. Removing the client revokes its
/// tokens at once. A person sees and changes their own clients; an administrator sees and removes everyone's. The agent data rules listed with a client are the install policy's rules that can hold for a call
/// through it: those whose <c>match</c> names no kind of agent other than <c>outside</c>, and no model provider or model location other than its connection's. A request signed in with an agent's token reaches
/// none of this (the console's gate on such requests), so an agent cannot make itself another token. <see cref="WhoAmI"/> answers any signed-in caller, an agent's token included.
/// Design: docs/agent-tools.md#mcp-clients
/// </summary>
[ApiController]
[Route("api/agents")]
public sealed class McpClientsController(ConsoleAgents agents, IUserAccounts users, McpClientConnections external) : ControllerBase
{
    /// <summary>What a person reads when no external model connection exists to register a client through.</summary>
    public const string NoConnection = "The client was not registered: there is no external model connection for an outside agent to connect through. Ask an administrator to add one.";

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
            modelConnection = AgentClientClaims.ConnectionOf(User),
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
        var locations = Locations();
        var tokens = rows.Select(r => r.Owner).Distinct(StringComparer.Ordinal).SelectMany(owner => agents.Store.Tokens(owner)).Where(t => t.Client is not null).ToLookup(t => t.Client!, StringComparer.Ordinal);
        return Ok(rows.Select(r => View(r, rules, locations, tokens[r.Id])));
    }

    /// <summary>The external model connections the person may register a client through, with the locality of each.</summary>
    [HttpGet("clients/connections")]
    [Authorize(Policies.Viewer)]
    public IActionResult Connections() => Ok(external.Available().Select(d => new { d.Name, locality = d.Location }));

    [HttpPost("clients")]
    [Authorize(Policies.Viewer)]
    public IActionResult Register([FromBody] McpClientBody body)
    {
        if (PersonId is not { } person) return NoPerson;
        if (ConnectionFor(body.Connection) is not { } connection) return ConnectionRefused(body.Connection);
        McpClientRow? row;
        try { row = agents.Store.RegisterClient(person, body.Name ?? "", connection, body.Description); }
        catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
        if (row is null) return Conflict(new { error = $"You already have an MCP client named '{body.Name?.Trim()}'. Issue it another token, or remove it first." });
        agents.Store.RecordAudit(null, null, "mcp-client-registered", person, "console", "1", "console", null, null, $"the MCP client '{row.Name}' was registered by its owner through the external model connection '{connection}'");
        return Ok(View(row, Rules(), Locations(), []));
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

    /// <summary>
    /// The external model connection a registration names, when the person may use it; with none named, the only one there is. Null when there is none, the name is not one of them, or several exist and none is
    /// named.
    /// </summary>
    private string? ConnectionFor(string? named)
    {
        var available = external.Available();
        if (string.IsNullOrWhiteSpace(named)) return available.Count == 1 ? available[0].Name : null;
        return available.FirstOrDefault(d => string.Equals(d.Name, named.Trim(), StringComparison.Ordinal))?.Name;
    }

    /// <summary>Why a registration names no connection the person may use, naming those they may.</summary>
    private IActionResult ConnectionRefused(string? named)
    {
        var available = external.Available().Select(d => $"'{d.Name}'").ToList();
        if (available.Count == 0) return BadRequest(new { error = NoConnection });
        return BadRequest(new
        {
            error = string.IsNullOrWhiteSpace(named)
                ? $"The client was not registered: name the external model connection it connects through ({string.Join(", ", available)})."
                : $"The client was not registered: there is no external model connection named '{named.Trim()}' for you to use. You may use {string.Join(", ", available)}.",
        });
    }

    /// <summary>The locality of each model connection by name, for the rules on <c>model-location</c>.</summary>
    private IReadOnlyDictionary<string, string> Locations() =>
        external.Available().ToDictionary(d => d.Name, d => d.Location, StringComparer.OrdinalIgnoreCase);

    /// <summary>The rules that can hold for some call through an MCP client: none names the built-in agent.</summary>
    private IReadOnlyList<AgentDataRule> Rules() => agents.Policy(out _).DataRules.Where(r => r.Match.Agent is null or "outside").ToList();

    /// <summary>Whether a rule can hold for a call through a client of <paramref name="connection"/>: its model provider and model location, when it names them, are the connection's.</summary>
    private static bool HoldsThrough(AgentDataRule rule, string connection, IReadOnlyDictionary<string, string> locations) =>
        (rule.Match.ModelProvider is null || string.Equals(rule.Match.ModelProvider, connection, StringComparison.OrdinalIgnoreCase))
        && (rule.Match.ModelLocation is null || !locations.TryGetValue(connection, out var location) || string.Equals(rule.Match.ModelLocation, location, StringComparison.OrdinalIgnoreCase));

    private object View(McpClientRow row, IReadOnlyList<AgentDataRule> rules, IReadOnlyDictionary<string, string> locations, IEnumerable<AgentTokenRow> tokens)
    {
        var now = DateTimeOffset.UtcNow;
        return new
        {
            row.Id,
            row.Name,
            row.Description,
            row.Connection,
            owner = row.Owner,
            ownerName = users.Get(row.Owner)?.DisplayName ?? row.Owner,
            row.CreatedAt,
            rules = rules.Where(r => HoldsThrough(r, row.Connection, locations)).Select(r => new { setting = r.Setting, match = r.Match.Yaml, channel = r.Match.Channel, r.Item, where = "agent-policy.yml" }),
            tokens = tokens.Select(t => new { t.Id, t.CreatedAt, t.ExpiresAt, t.RevokedAt, t.LastUsedAt, active = t.IsActiveAt(now) }),
        };
    }
}
