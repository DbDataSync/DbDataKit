using DbDataKit.Config.Yaml;
using DbDataKit.Web.Auth;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>
/// The servers a console joins at its start, listed in the <c>setup:</c> section of its <c>settings.yaml</c>: each entry names the kind of server and the
/// folder the console writes that server's <c>join-request.yaml</c> into, a folder the server's container also mounts (Docker Compose's shared volume
/// <c>join</c>). The server takes the request from there at its start and joins as if a person had run the <c>pair</c> command.
/// <code>
/// setup:
///   servers:
///     - server: gateway
///       folder: /join/gateway
/// </code>
/// Design: docs/install.md#trusted-suite-peers-the-console-joins-at-its-start
/// </summary>
public static class ConsoleSetupServers
{
    public const string Section = "setup";
    public const string Key = "servers";

    /// <summary>The settings of the <c>setup:</c> section read here; the section's other setting, <c>link_lifetime_hours</c>, is the setup link's (<see cref="SetupLinkSettingsFile"/>).</summary>
    public static IReadOnlyCollection<string> Settings { get; } = [Key];

    /// <summary>What a token made for a listed server is labelled with (<see cref="JoinTokenRecord.MadeByName"/>); a later start finds the server's last token by it.</summary>
    public static string Label(JoiningServer server) => $"{Section}.{Key} {server.Folder}";

    /// <summary>A server the console joins: its kind (gateway, runner, workspace), the folder its join request is written to, and the group a Gateway or Runner joins.</summary>
    public sealed record JoiningServer(string Server, string Folder, string? Group = null);

    private static readonly string[] EntryKeys = ["server", "folder", "group"];

    /// <summary>The servers <paramref name="settingsFile"/> lists; none when the file or the section is not there.</summary>
    /// <exception cref="InvalidOperationException">The section cannot be used; the message names the file and what is wrong.</exception>
    public static IReadOnlyList<JoiningServer> Read(string settingsFile)
    {
        if (!File.Exists(settingsFile)) return [];
        var diagnostics = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(File.ReadAllText(settingsFile), settingsFile, diagnostics);
        if (diagnostics.FirstOrDefault(d => d.Severity == ConfigSeverity.Error) is { } error)
            throw new InvalidOperationException($"{settingsFile}: the file is not valid YAML ({error.Message}, line {error.Line}).");
        if (root is not YamlMapping mapping || mapping.Get(Section) is not { } section || section is YamlScalar { Value.Length: 0 }) return [];
        if (section is not YamlMapping setup)
            throw new InvalidOperationException($"{settingsFile}: {Section} is a set of settings, such as {Key} and link_lifetime_hours.");
        if (setup.Get(Key) is not { } list || list is YamlScalar { Value.Length: 0 }) return [];
        if (list is not YamlSequence items)
            throw new InvalidOperationException($"{settingsFile}: {Section}.{Key} is a list of servers, each with server and folder.");

        var listed = new List<JoiningServer>();
        foreach (var item in items.Items)
        {
            var at = $"{settingsFile}, line {item.Line}";
            if (item is not YamlMapping entry)
                throw new InvalidOperationException($"{at}: an entry of {Section}.{Key} has server and folder, such as server: gateway and folder: /join/gateway.");
            if (entry.Entries.FirstOrDefault(e => !EntryKeys.Contains(e.Key.Value)) is { } other)
                throw new InvalidOperationException($"{at}: {other.Key.Value} is not a setting of an entry of {Section}.{Key}; an entry has {string.Join(", ", EntryKeys)}.");
            string? Value(string key) => entry.Get(key) switch
            {
                null => null,
                YamlScalar s => s.Value.Length == 0 ? null : s.Value,
                _ => throw new InvalidOperationException($"{at}: {key} is a single value."),
            };
            var server = Value("server") ?? throw new InvalidOperationException($"{at}: the entry names no server ({string.Join(", ", ConsoleJoins.Products.Keys)}).");
            if (!ConsoleJoins.Products.ContainsKey(server))
                throw new InvalidOperationException($"{at}: '{server}' is not a server that joins the console; it is one of {string.Join(", ", ConsoleJoins.Products.Keys)}.");
            var folder = Value("folder") ?? throw new InvalidOperationException($"{at}: the entry names no folder to write its join request into.");
            if (!Path.IsPathFullyQualified(folder))
                throw new InvalidOperationException($"{at}: the folder '{folder}' is not a full path; write the folder as the console's container sees it, such as /join/{server}.");
            var listing = new JoiningServer(server, Path.TrimEndingDirectorySeparator(folder), Value("group"));
            if (new JoinScope(server, ServerRole.Admin, listing.Group).Problem() is { } problem)
                throw new InvalidOperationException($"{at}: the server cannot be joined: {problem}.");
            if (listed.Any(m => string.Equals(m.Folder, listing.Folder, StringComparison.Ordinal)))
                throw new InvalidOperationException($"{at}: the folder {listing.Folder} is named by two entries; each server has a folder of its own.");
            listed.Add(listing);
        }
        return listed;
    }

    /// <summary>
    /// Writes a join request for each listed server that needs one, and returns the files written. A server needs one when the console made no token for
    /// it yet (the console's first start with the server listed) or when its last token ended unused (a server that did not start in time gets a new
    /// request at the console's next start, replacing the one that ended). A server whose token is waiting or was spent (it joined) gets none, and
    /// neither does one whose token a person cancelled on the Add a server screen. The token has the administrator ceiling and is audited
    /// as <see cref="ConsoleJoins.InviteVerb"/> by the console itself.
    /// </summary>
    /// <param name="console">The address the peers reach the console's listener for peers at.</param>
    /// <param name="rootFingerprint">The fingerprint of the suite's root, which the request pins.</param>
    public static async Task<IReadOnlyList<string>> WriteRequestsAsync(IReadOnlyList<JoiningServer> servers, ConsoleJoins joins, Uri console, string rootFingerprint, TimeProvider? clock = null,
        CancellationToken ct = default)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var written = new List<string>();
        if (servers.Count == 0) return written;
        var tokens = joins.Tokens.All();
        foreach (var server in servers)
        {
            var label = Label(server);
            var last = tokens.Where(t => t.MadeByName == label).MaxBy(t => t.MadeAt);
            if (last is not null && last.StateAt(now) != JoinTokenState.Expired) continue;
            var minted = await joins.MintAsync(new JoinScope(server.Server, ServerRole.Admin, server.Group), ConsoleSettings.Product, label, actorKind: "service", ct: ct);
            var path = ServerJoin.RequestPath(server.Folder);
            JoinRequestFile.From(console.GetLeftPart(UriPartial.Authority), Thumbprints.Format(rootFingerprint), minted.Token).Write(path);
            written.Add(path);
        }
        return written;
    }
}
