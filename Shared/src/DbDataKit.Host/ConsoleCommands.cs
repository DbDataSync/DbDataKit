using System.Globalization;
using System.Text;
using DbDataKit.Hosting.Startup;

namespace DbDataKit.Host;

/// <summary>What the console answered a command the host passed to it, as the host checked it.</summary>
/// <param name="ExitCode">The console's exit code, from 0 to 255.</param>
/// <param name="Output">What it wrote to its standard output, cleaned of control characters.</param>
/// <param name="Errors">What it wrote to its standard error, cleaned the same way.</param>
public sealed record ConsoleAnswer(int ExitCode, string Output, string Errors);

/// <summary>The host could not ask the console: no console runs on this machine, or its container does not run.</summary>
public sealed class ConsoleCommandException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The commands of <c>dbdatakit</c> that are not the host's own. A command whose first word names a service of the machine (<c>runner secret set ...</c>)
/// is that service's: the host runs the service's program with the other words in the service's running container; any other command is the
/// console's, run as <c>dbdatakit-console</c> with all the words. Either way the program runs as the service's account, through no shell, with what was
/// piped into the host's command on its standard input (at most <see cref="MaxInputBytes"/>), so a secret reaches a command such as <c>secret set</c>
/// without being an argument, and the program reaches its running service on the service's local channel, inside the container. What the program
/// answers is text the host prints and an exit code it returns; the host never runs anything the answer says. Before it prints the text, the host drops
/// every control character but the newline and the tab, and the characters that reorder text, so an answer cannot move the terminal's cursor, set its
/// title or hide words; and it keeps at most <see cref="MaxCharacters"/> characters of each stream.
/// Design: docs/host-service.md#other-commands-through-the-console
/// </summary>
public static class ConsoleCommands
{
    /// <summary>The most characters of each stream of the console's answer the host prints.</summary>
    public const int MaxCharacters = 4 * 1024 * 1024;

    /// <summary>The most bytes of standard input the host passes to the console.</summary>
    public const int MaxInputBytes = 1024 * 1024;

    /// <summary>The commands that are the host's own; every other first word is a service's or the console's.</summary>
    public static IReadOnlySet<string> HostCommands { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "serve", "check", "status", "logs", "config", "journal", "front", "key", "settings", "state", "upgrade", "release", "join", "vm", "seed", "container", "help", "-h", "--help",
    };

    /// <summary>
    /// The words a service's program is given for <paramref name="arguments"/>, the words typed after <c>dbdatakit</c>: without a first word that names the
    /// service, and the service (the console when no service is named).
    /// </summary>
    /// <exception cref="ConsoleCommandException">The first word names a service of the suite that this machine does not run.</exception>
    public static (SuiteService Service, IReadOnlyList<string> Words) Target(HostSettings settings, IReadOnlyList<string> arguments)
    {
        if (arguments.Count > 0 && SuiteServices.All.FirstOrDefault(s => s.ShortName == arguments[0]) is { } named)
        {
            if (!settings.Services.Any(s => s.Service == named))
                throw new ConsoleCommandException($"This machine runs no {named.ShortName}: its settings name {string.Join(", ", settings.Services.Select(s => s.Name))}.");
            return (named, [.. arguments.Skip(1)]);
        }
        return (SuiteServices.Console, arguments);
    }

    /// <summary>
    /// Asks the service <paramref name="arguments"/> name (<see cref="Target"/>) on the machine <paramref name="settings"/> describe to answer them, with
    /// <paramref name="input"/> on the program's standard input, or nothing when it is null.
    /// </summary>
    /// <exception cref="ConsoleCommandException">The settings name no such service, or its container is not running.</exception>
    public static async Task<ConsoleAnswer> AskAsync(HostSettings settings, IServiceContainers platform, IReadOnlyList<string> arguments, CancellationToken cancel, ReadOnlyMemory<byte>? input = null)
    {
        var (target, words) = Target(settings, arguments);
        var service = settings.Services.FirstOrDefault(s => s.Service == target)
            ?? throw new ConsoleCommandException($"'{arguments.FirstOrDefault()}' is not a command of the host service, and this machine runs no console to ask: its settings name {string.Join(", ", settings.Services.Select(s => s.Name))}.");
        var name = $"{settings.Prefix}-{service.Name}";
        var found = await platform.FindAsync(name, cancel);
        if (found is not { State: ServiceContainerState.Running } || found.Host != settings.Prefix)
            throw new ConsoleCommandException(target == SuiteServices.Console && words.Count == arguments.Count
                ? $"'{arguments.FirstOrDefault()}' is not a command of the host service, and the console's container {name} is not running to answer it; start the host service, or see `dbdatakit status`."
                : $"The {service.Name}'s container {name} is not running to answer it; start the host service, or see `dbdatakit status`.");
        string[] command = [target.Program, .. words];
        var (exit, stdout, stderr) = input is { } given
            ? await platform.ExecAsync(found.Id, command, given, cancel)
            : await platform.ExecAsync(found.Id, command, cancel);
        return Check(exit, stdout, stderr);
    }

    /// <summary>The console's answer as the host prints it: its exit code kept from 0 to 255 (any other is 1), and each stream cleaned.</summary>
    public static ConsoleAnswer Check(int exitCode, string stdout, string stderr) =>
        new(exitCode is >= 0 and <= 255 ? exitCode : 1, Clean(stdout), Clean(stderr));

    /// <summary>
    /// The text without control characters other than the newline and the tab (an escape sequence is left as its printable part), without the
    /// characters that reorder text (U+202A to U+202E, U+2066 to U+2069), and cut at <see cref="MaxCharacters"/> with a line that says so.
    /// </summary>
    public static string Clean(string text)
    {
        var cleaned = new StringBuilder(Math.Min(text.Length, MaxCharacters));
        foreach (var c in text)
        {
            if (cleaned.Length == MaxCharacters)
            {
                cleaned.Append(CultureInfo.InvariantCulture, $"\n[the host printed the first {MaxCharacters} characters of the console's answer]\n");
                break;
            }
            if (c is '\n' or '\t' || (!char.IsControl(c) && c is not (>= '‪' and <= '‮') and not (>= '⁦' and <= '⁩'))) cleaned.Append(c);
        }
        return cleaned.ToString();
    }
}
