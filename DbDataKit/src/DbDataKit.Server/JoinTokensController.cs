using System.Text.Json.Nodes;
using DbDataKit.Operations;
using DbDataKit.Web.Auth;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

/// <param name="Product">The server the token is for: <c>gateway</c>, <c>runner</c> or <c>workspace</c>.</param>
/// <param name="Roles">The role ceiling the console has on that server; admin when empty.</param>
/// <param name="Group">The group the server joins; none when empty.</param>
/// <param name="Minutes">How long the token works, 1 to 1440; 15 when not given.</param>
/// <param name="Url">The address the server's machine reaches the console at; the console's own public address when empty.</param>
/// <param name="Services">For <c>host</c>: the services the machine may join (<c>runner:eu</c> names a Runner's group).</param>
/// <param name="Machine">For <c>host</c>: the machine the token joins, which the host's certificate names.</param>
public sealed record JoinTokenRequest(string? Product, IReadOnlyList<string>? Roles, string? Group, int? Minutes, string? Url, IReadOnlyList<string>? Services = null, string? Machine = null);

/// <summary>A token just made: the command to run on the server's machine, shown once, and the token's id, scope and end.</summary>
/// <param name="Loopback">The command names a loopback address, which only a server on the console's machine reaches.</param>
public sealed record JoinTokenMade(string Command, string TokenId, string Product, IReadOnlyList<string> Roles, string? Group, DateTimeOffset Expires, bool Loopback)
{
    /// <summary>A machine's token (<c>host</c>), which its command asks for when it runs rather than carrying it; null for a server's, whose command holds it.</summary>
    public string? Token { get; init; }

    /// <summary>The services a machine's token names; null for a server's.</summary>
    public IReadOnlyList<string>? Services { get; init; }

    /// <summary>The machine a machine's token joins; null for a server's.</summary>
    public string? Machine { get; init; }
}

/// <summary>What the Add a server form offers, from the console's own definitions: the servers that join, the roles a ceiling can hold, the ceiling a
/// token gets when none is chosen, and how long a token works when not told and at most.</summary>
public sealed record JoinChoices(IReadOnlyList<JoinProduct> Products, IReadOnlyList<string> Roles, IReadOnlyList<string> DefaultRoles, int DefaultMinutes, int MaxMinutes,
    JoinMachineChoice Machine)
{
    public static JoinChoices Current { get; } = new(ConsoleJoins.Joinable, ServerRoles.Names(ServerRoles.All), ServerRoles.Names(JoinTokens.DefaultCeiling),
        (int)JoinTokens.DefaultLifetime.TotalMinutes, (int)JoinTokens.MaxLifetime.TotalMinutes, JoinMachineChoice.Current);
}

/// <summary>
/// The token for a machine's services, which the form offers beside the single servers: its product id (<c>host</c>), its names, the services a
/// machine's host joins, and those that take a group.
/// </summary>
public sealed record JoinMachineChoice(string Id, string Label, string Noun, IReadOnlyList<string> Services, IReadOnlyList<string> GroupServices)
{
    public static JoinMachineChoice Current { get; } = new(ConsoleHosts.Product, "A machine's services (host service)", "machine",
        [.. ConsoleHosts.Services.Select(s => s.ShortName)], [.. ConsoleHosts.GroupServices.Select(s => s.ShortName)]);
}

/// <summary>A token that waits to be used, as the Add a server screen lists it: never its value.</summary>
public sealed record WaitingJoinToken(string Id, string Product, IReadOnlyList<string> Roles, string? Group, string MadeBy, DateTimeOffset MadeAt, DateTimeOffset Expires, int Tries)
{
    /// <summary>The machine a machine's token joins; null for a server's.</summary>
    public string? Machine { get; init; }
}

/// <summary>
/// The join tokens of the Add a server screen: make one and get the command that spends it, list the ones still waiting, cancel one. Each route runs one of
/// <see cref="ServerAreaOperations"/> as the signed-in person, the same operation an agent calls; its decision point refuses one who is not an administrator,
/// since a token lets a server join with the console's signing key. The operation records each call (<c>join-token.create</c>, <c>join-token.cancel</c>),
/// never with the token's value.
/// Design: docs/install.md#joining-the-console
/// </summary>
[ApiController]
[Authorize(Policy = Policies.Viewer)]
[Route("api/join-tokens")]
public sealed class JoinTokensController(ServerAreaOperations operations, OperationPipeline pipeline, CurrentUser currentUser) : ControllerBase
{
    /// <summary>What the form offers; the same for everyone, so any signed-in person may read it.</summary>
    [HttpGet("choices")]
    public IActionResult Choices() => Ok(JoinChoices.Current);

    [HttpGet]
    public async Task<IActionResult> Waiting(CancellationToken cancellation)
    {
        var result = await OperationActions.RunAsync(pipeline, operations.TokenList, currentUser, OperationActions.Input(), cancellation);
        return result.Error is { } error ? OperationActions.Refused(error) : Ok(((JoinTokenList)result.Value!).Tokens);
    }

    [HttpPost]
    public async Task<IActionResult> Make([FromBody] JoinTokenRequest request, CancellationToken cancellation)
    {
        var roles = request.Roles is null ? null : new JsonArray([.. request.Roles.Select(r => (JsonNode?)JsonValue.Create(r))]);
        var services = request.Services is null ? null : new JsonArray([.. request.Services.Select(r => (JsonNode?)JsonValue.Create(r))]);
        var input = OperationActions.Input(("product", request.Product), ("roles", roles), ("group", request.Group), ("minutes", request.Minutes), ("url", request.Url), ("services", services), ("machine", request.Machine));
        var result = await OperationActions.RunAsync(pipeline, operations.TokenCreate, currentUser, input, cancellation);
        if (result.Error is { } error) return OperationActions.Refused(error);
        // the answer holds the token: no cache along the way keeps it
        Response.Headers.CacheControl = "no-store";
        return Ok(result.Value);
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> Cancel(string id, CancellationToken cancellation)
    {
        var result = await OperationActions.RunAsync(pipeline, operations.TokenCancel, currentUser, OperationActions.Input(("id", id)), cancellation);
        return result.Error is { } error ? OperationActions.Refused(error) : NoContent();
    }
}
