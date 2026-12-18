using System.Text;
using System.Text.RegularExpressions;

namespace DbDataKit.Hosting.Startup;

/// <summary>
/// The group a server of a group (a Runner) belongs to: the line <c>group:</c> of its <c>server.yaml</c>. Servers that share a state database and a
/// group are one group: they share the group's rows of the state, its instance id and its queue. The group is read before the server reaches the
/// console, because it decides which rows of the state are the server's, so it is a line of the server's own settings file and never a setting the
/// console sends. The host service writes it from the server's entry in <c>host.yaml</c>; a server started by hand has it written by its
/// administrator. Without the line the server is in <see cref="Default"/>.
/// Design: docs/host-service.md#a-runners-group
/// </summary>
public static partial class ServerGroup
{
    /// <summary>The key of the line in <c>server.yaml</c> and in a service's entry of <c>host.yaml</c>.</summary>
    public const string SettingsKey = "group";

    /// <summary>The group of a server whose settings name none.</summary>
    public const string Default = "main";

    /// <summary>What a group name is, said the same way wherever one is refused.</summary>
    public const string Rule = "1 to 64 lowercase letters, digits, '-' or '_', starting with a letter or digit";

    /// <summary>Why <paramref name="name"/> is not a group name, or null when it is one.</summary>
    public static string? Problem(string name) => NameRule().IsMatch(name) ? null : $"'{name}' is not a group name: use {Rule}";

    /// <summary>
    /// The group the <c>group:</c> line of <paramref name="settingsFile"/> names, or null when the file or the line is not there.
    /// </summary>
    /// <exception cref="InvalidOperationException">The line is there and names no group; the message names the file and the line.</exception>
    public static string? Read(string settingsFile)
    {
        string text;
        try
        {
            using var stream = new FileStream(settingsFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            text = reader.ReadToEnd();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        return ReadText(text, settingsFile);
    }

    /// <summary>The group the <c>group:</c> line of a settings file's <paramref name="text"/> names, or null without the line; <paramref name="source"/> names the file in a refusal.</summary>
    /// <exception cref="InvalidOperationException">The line names no group.</exception>
    public static string? ReadText(string text, string source)
    {
        var match = GroupLine().Match(text);
        if (!match.Success) return null;
        var value = match.Groups["value"].Value.Trim().Trim('"', '\'');
        var line = text[..match.Index].Count(c => c == '\n') + 1;
        if (Problem(value) is { } problem) throw new InvalidOperationException($"{source}: `{SettingsKey}` (line {line}): {problem}.");
        return value;
    }

    /// <summary>
    /// <paramref name="text"/> with its <c>group:</c> line naming <paramref name="group"/>: the line is replaced when there is one, and added at the
    /// end, under a comment, when there is none. The rest of the file, comments and all, is kept.
    /// </summary>
    public static string WithGroup(string text, string group)
    {
        if (Problem(group) is { } problem) throw new ArgumentException(problem + ".", nameof(group));
        var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var match = GroupLine().Match(text);
        return match.Success
            ? text[..match.Index] + $"{SettingsKey}: {group}" + text[(match.Index + match.Length)..]
            : text.TrimEnd('\r', '\n') + (text.Length == 0 ? "" : newLine)
              + "# The group this server belongs to, read before it opens its state. It never changes: a server of another group is a new server." + newLine
              + $"{SettingsKey}: {group}" + newLine;
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex NameRule();

    // the top-level line `group: <name>`, with an optional comment after it
    [GeneratedRegex(@"^group:[ \t]*(?<value>[^#\r\n]*?)[ \t]*(?:#[^\r\n]*)?(?=\r?$)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex GroupLine();
}
