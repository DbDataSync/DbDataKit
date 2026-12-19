namespace DbDataKit.Cli;

/// <summary>
/// Commands that were removed and are refused with what to do instead, in every command line of the suite (<see cref="NounRouter"/> and Build's own parser ask here first). Any other unknown
/// command gets the plain "is not a command" answer.
/// Design: docs/agent-tools.md#mcp-clients
/// </summary>
public static class RemovedCommands
{
    /// <summary>The refusal of <c>ui mcp</c>, which served a command line's verbs to an agent over standard input and output.</summary>
    public const string UiMcp = "'ui mcp' was removed: no command line serves MCP. Connect the agent to the Gateway's MCP endpoint, https://<gateway>/mcp, "
        + "with an access token of the identity home issued to a registered MCP client (the console's Agents page, tab MCP clients), sent as 'Authorization: Bearer <token>'.";

    /// <summary>The refusal for <paramref name="args"/> when they start with a removed command, or null.</summary>
    public static string? RefusalOf(IReadOnlyList<string> args) =>
        args.Count >= 2 && args[0] == "ui" && args[1] == "mcp" ? UiMcp : null;
}
