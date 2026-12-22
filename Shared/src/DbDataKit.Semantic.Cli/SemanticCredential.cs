using DbDataKit.Cli;

namespace DbDataKit.Semantic.Cli;

/// <summary>
/// The credential a <c>semantic</c> verb runs as: a person's password (with <c>--user</c>) or a token (a personal access token or an access token of the identity home), asked for when the verb runs.
/// At a terminal the prompt hides what is typed (<see cref="HiddenInput"/>); otherwise one line of standard input is read, so a script pipes it in. It is never an argument, an environment variable or a
/// setting, so an agent offered these verbs never carries it in a call.
/// Design: docs/semantic/architecture.md#agents-and-the-console-r4
/// </summary>
public static class SemanticCredential
{
    /// <summary>The prompt for a token, shown when no <c>--user</c> is given.</summary>
    public const string TokenPrompt = "Personal access token or identity-home access token: ";

    /// <summary>The password of <paramref name="user"/>, asked for.</summary>
    public static string Password(string user, CliContext context) => Ask($"Password of {user}: ", $"the password of {user}", context);

    /// <summary>A personal access token or an access token of the identity home, asked for.</summary>
    public static string Token(CliContext context) => Ask(TokenPrompt, "a personal access token or an identity-home access token", context).Trim();

    private static string Ask(string prompt, string what, CliContext context)
    {
        var value = (ReferenceEquals(context.In, Console.In) ? HiddenInput.Read(prompt) : null) ?? context.In.ReadLine();
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException($"No credential was given: type {what} when asked at a terminal, or pipe it to standard input.")
            : value;
    }
}
