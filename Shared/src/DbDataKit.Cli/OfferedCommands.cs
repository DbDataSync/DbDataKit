using System.Text.Json.Nodes;

namespace DbDataKit.Cli;

/// <summary>Which of a product's commands are offered to an agent as tools.</summary>
/// <param name="Excluded">Commands never offered, as <c>noun</c> or <c>noun verb</c>: the long-running and interactive ones, and anything that takes a secret or returns rows.</param>
/// <param name="AllowWrites">Also offer the commands that change files or the system. Without it only the ones that read are offered.</param>
/// <param name="RefuseData">Leave out the commands whose traits say they read data (an agent whose policy keeps data from its model).</param>
public sealed record McpOptions(IReadOnlySet<string> Excluded, bool AllowWrites = false, bool RefuseData = false)
{
    /// <summary>The commands every product keeps out: the ones that run for ever or ask questions on a terminal.</summary>
    public static readonly IReadOnlySet<string> Always = new HashSet<string>(StringComparer.Ordinal) { "server run", "server setup" };
}

/// <summary>
/// A product's commands as agent tools: every offered command is a tool, a call runs it in process with <c>--format json</c>, and the result is the command's document. The tools come from
/// the router's verbs, so a command added to the router is offered (or kept out by its effect class) without anything written here. A tool takes the words and options after the verb as a
/// list (<c>args</c>); the verb's usage line says what they are.
/// </summary>
public static class OfferedCommands
{
    /// <summary>The longest document returned in a tool result; a larger one is cut.</summary>
    public const int MaxDocumentCharacters = 120_000;

    /// <summary>The commands offered under these options, in the order of the router.</summary>
    public static List<(string Name, Noun Noun, Verb Verb)> Offered(NounRouter router, McpOptions options)
    {
        var tools = new List<(string Name, Noun Noun, Verb Verb)>();
        foreach (var noun in router.Nouns)
        {
            if (options.Excluded.Contains(noun.Name) || McpOptions.Always.Contains(noun.Name)) continue;
            // a one-word command (`pair`) is run by a person on the machine itself with what was given to them; it is never a tool
            if (noun.Direct is not null) continue;
            foreach (var verb in noun.Verbs)
            {
                string command = $"{noun.Name} {verb.Name}";
                if (options.Excluded.Contains(command) || McpOptions.Always.Contains(command)) continue;
                var traits = verb.EffectiveTraits;
                if (!options.AllowWrites && traits.Changes()) continue;
                if (options.RefuseData && traits.HasFlag(Traits.ReadsData)) continue;
                tools.Add((ToolName(noun, verb), noun, verb));
            }
        }
        return tools;
    }

    public static string ToolName(Noun noun, Verb verb) => (noun.Name + "_" + verb.Name).Replace('-', '_');

    /// <summary>One tool: its name, what it does, its effect, the usage line, and the schema of its input.</summary>
    public static JsonObject Describe(string name, Noun noun, Verb verb) => new()
    {
        ["name"] = name,
        ["description"] = $"{verb.Summary}. [{verb.Effect.Describe()}] Usage: {noun.Name} {verb.Name}{(verb.Usage.Length > 0 ? " " + verb.Usage : "")}",
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["properties"] = new JsonObject
            {
                ["args"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject { ["type"] = "string" },
                    ["description"] = "The words and options after the command, one per element, as in the usage line.",
                },
            },
        },
        ["annotations"] = new JsonObject
        {
            ["readOnlyHint"] = !verb.EffectiveTraits.Changes(),
            ["traits"] = new JsonArray([.. verb.EffectiveTraits.Names().Select(n => (JsonNode)JsonValue.Create(n)!)]),
        },
    };

    /// <summary>
    /// Runs one command in process with <c>--format json</c> and returns its document (or, when it wrote none, what it wrote to standard error), cut at <see cref="MaxDocumentCharacters"/>. The agent runtime
    /// (<c>DbDataKit.Agents</c>) calls it, so a tool result is the command's own document.
    /// </summary>
    public static async Task<(string Text, bool IsError)> RunToolAsync(NounRouter router, Noun noun, Verb verb, IReadOnlyList<string> arguments, CancellationToken cancellation = default)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = await router.RunAsync([noun.Name, verb.Name, .. arguments, "--format", "json"], new CliContext(output, error, TextReader.Null, cancellation)).ConfigureAwait(false);
        string text = output.ToString().Trim();
        if (text.Length == 0) text = error.ToString().Trim();
        if (text.Length > MaxDocumentCharacters) text = text[..MaxDocumentCharacters] + "\n(cut: the document is longer than a tool result may be)";
        return (text, exit != 0);
    }
}
