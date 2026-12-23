using System.Text;
using DbDataKit.Config.Yaml;

namespace DbDataKit.Web.Trust;

/// <summary>A file that cannot be used as a join request; the message names the file and what is wrong.</summary>
public sealed class JoinRequestFileException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The join a server makes at its next start, <c>join-request.yaml</c> in its data folder (format <c>join-request/2</c>): the address of the console's
/// listener for peers and the fingerprint of the suite's root, which the console's certificate there must chain to, the single-use token, and optionally
/// the address the console should call the server at and the name the console lists it under. The <c>pair</c> command writes
/// it and the service reads it at its join step and deletes it once joined. It holds the token, so on Linux it is written readable by its owner only.
/// </summary>
/// <param name="Console">The https address of the console's listener for peers.</param>
/// <param name="SuiteRoot">The SHA-256 of the suite's root certificate, 64 lower-case hex digits (written <c>sha256:</c> and the digits).</param>
/// <param name="Token">The join token, as <see cref="JoinTokenText.Normalize"/> writes it.</param>
/// <param name="Address">The address the console calls this server at; null to let the server say its own.</param>
/// <param name="Name">The name the console lists this server under; null to let the server give its machine's name.</param>
public sealed record JoinRequestFile(Uri Console, string SuiteRoot, string Token, Uri? Address = null, string? Name = null)
{
    public const string Schema = "join-request/2";
    public const string FileName = "join-request.yaml";

    private static readonly string[] Keys = ["schema", "console", "suite_root", "token", "address", "name"];

    /// <summary>The longest name a server is listed under; the console refuses a longer one.</summary>
    public const int MaxNameLength = 100;

    /// <summary>A request from what a person typed; throws <see cref="ArgumentException"/> naming the value that is not right.</summary>
    public static JoinRequestFile From(string console, string suiteRoot, string token, string? address = null, string? name = null)
    {
        if (JoinAddresses.Problem(console) is { } c) throw new ArgumentException($"The console's address '{console}' cannot be used: {c}.", nameof(console));
        var thumbprint = Thumbprints.Parse(suiteRoot) ?? throw new ArgumentException($"The suite's root is written {Thumbprints.Prefix} and 64 hex digits, as the console printed it.", nameof(suiteRoot));
        var normal = JoinTokenText.Normalize(token) ?? throw new ArgumentException("That is not a join token (26 letters and digits, as the console printed it).", nameof(token));
        if (address is not null && JoinAddresses.Problem(address) is { } a) throw new ArgumentException($"The address '{address}' cannot be used: {a}.", nameof(address));
        if (name is not null && (name.Trim().Length == 0 || name.Length > MaxNameLength || name.Any(char.IsControl)))
            throw new ArgumentException($"The name '{name}' cannot be used: it has 1 to {MaxNameLength} characters and no control characters.", nameof(name));
        return new JoinRequestFile(new Uri(console), thumbprint, normal, address is null ? null : new Uri(address), name?.Trim());
    }

    /// <summary>
    /// The request as its file holds it. <c>setup invite --format json</c> gives this text to the host service, which writes it into the server's
    /// host folder as the server's own account.
    /// </summary>
    public string Text()
    {
        var text = new StringBuilder()
            .Append("# A join this server makes at its next start; the service deletes this file once it has joined. It holds a single-use token: do not copy it.\n")
            .Append("schema: ").Append(Schema).Append('\n')
            .Append("console: ").Append(YamlText.Scalar(Text(Console))).Append('\n')
            .Append("suite_root: ").Append(YamlText.Scalar(Thumbprints.Format(SuiteRoot))).Append('\n')
            .Append("token: ").Append(YamlText.Scalar(Token)).Append('\n');
        if (Address is not null) text.Append("address: ").Append(YamlText.Scalar(Text(Address))).Append('\n');
        if (Name is not null) text.Append("name: ").Append(YamlText.Scalar(Name)).Append('\n');
        return text.ToString();
    }

    /// <summary>Writes the request to <paramref name="path"/>, replacing one that is there.</summary>
    public void Write(string path) => WriteText(path, Text());

    /// <summary>
    /// Writes a request's text, as <see cref="Text()"/> gives it, to <paramref name="path"/> the way <see cref="Write"/> does, then reads it back:
    /// throws <see cref="JoinRequestFileException"/> naming the file, and leaves no file, when the text is not a request this program reads.
    /// </summary>
    public static void WriteText(string path, string text)
    {
        WriteRestricted(path, text);
        try { _ = Read(path); }
        catch (JoinRequestFileException)
        {
            Delete(path);
            throw;
        }
    }

    private static void WriteRestricted(string path, string text)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temp = full + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var stream = new FileStream(temp, options)) stream.Write(new UTF8Encoding(false).GetBytes(text));
        File.Move(temp, full, overwrite: true);
    }

    /// <summary>The request in <paramref name="path"/>, or null when there is none; throws <see cref="JoinRequestFileException"/> naming the file when it cannot be used.</summary>
    public static JoinRequestFile? Read(string path)
    {
        if (!File.Exists(path)) return null;
        string text;
        try { text = File.ReadAllText(path).TrimStart('﻿'); }
        catch (IOException ex) { throw new JoinRequestFileException($"The join request '{path}' cannot be read: {ex.Message}", ex); }
        var diagnostics = new List<ConfigDiagnostic>();
        if (StrictYamlReader.Read(text, path, diagnostics) is not YamlMapping map)
            throw new JoinRequestFileException(diagnostics.Count > 0 ? $"The join request '{path}' is not valid YAML: {diagnostics[0]}" : $"The join request '{path}' is empty.");

        string? Value(string key) => map.Get(key) switch
        {
            null => null,
            YamlScalar s => s.Value,
            _ => throw new JoinRequestFileException($"The join request '{path}': '{key}' is a single value."),
        };

        var schema = Value("schema");
        if (schema != Schema)
            throw new JoinRequestFileException(schema is null
                ? $"The join request '{path}' has no 'schema'; this program reads {Schema}. Run the pair command again."
                : $"The join request '{path}' is {schema}; this program reads {Schema}. Run the pair command of this program's version again.");
        if (map.Entries.FirstOrDefault(e => !Keys.Contains(e.Key.Value)) is { } unknown)
            throw new JoinRequestFileException($"The join request '{path}' has the key '{unknown.Key.Value}', which {Schema} does not have. Run the pair command again.");
        try
        {
            return From(Value("console") ?? throw Missing("console"), Value("suite_root") ?? throw Missing("suite_root"), Value("token") ?? throw Missing("token"), Value("address"), Value("name"));
        }
        catch (ArgumentException ex) { throw new JoinRequestFileException($"The join request '{path}' cannot be used: {ex.Message.Split(" (Parameter")[0]}", ex); }

        JoinRequestFileException Missing(string key) => new($"The join request '{path}' has no '{key}'. Run the pair command again.");
    }

    /// <summary>Deletes the request at <paramref name="path"/>; nothing when there is none.</summary>
    public static void Delete(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }

    // an address as the join sends it: scheme, host and port, no trailing slash
    internal static string Text(Uri uri) => uri.GetLeftPart(UriPartial.Authority);
}
