using System.Text;

namespace DbDataKit.Cli;

/// <summary>
/// The one way a command line of the suite asks a person for a password, a passphrase, a secret value or a token: the prompt on standard error, and
/// what the person types read from the terminal without echo. A command that takes such a value asks with <see cref="Read"/> when it runs at a
/// terminal, and reads its standard input when something is piped in, so a script and the host service's calls into a container still work; the
/// value is never an argument.
/// Design: docs/install-hardening.md#passwords-and-secrets-on-the-command-line
/// </summary>
public static class HiddenInput
{
    /// <summary>True when standard input is a terminal a person can type at.</summary>
    public static bool HasTerminal => !Console.IsInputRedirected;

    /// <summary>
    /// Writes <paramref name="prompt"/> to standard error and reads one line from the terminal without echo (Backspace removes the last character).
    /// Null when standard input is not a terminal, so the caller reads what was piped in instead.
    /// </summary>
    public static string? Read(string prompt)
    {
        if (Console.IsInputRedirected) return null;
        Console.Error.Write(prompt);
        var typed = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace) { if (typed.Length > 0) typed.Length--; continue; }
            if (!char.IsControl(key.KeyChar)) typed.Append(key.KeyChar);
        }
        Console.Error.WriteLine();
        return typed.ToString();
    }
}
