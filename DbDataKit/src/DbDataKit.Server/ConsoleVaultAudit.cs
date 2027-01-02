using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Config.Git;
using DbDataKit.Operations;
using DbDataKit.Secrets.Store;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>
/// What an administrator chose about the audit logs of the zones' OpenBao nodes: <c>vault-audit.yaml</c> (format <c>vault-audit/1</c>) of the
/// console's configuration repository, which the host of each node asks the console for.
/// <code>
/// schema: vault-audit/1
/// log:
///   days: 30
///   syslog: "tls://logs.example.com:6514"
///   syslog_ca: "-----BEGIN CERTIFICATE-----\n..."
/// </code>
/// A file that is absent holds the defaults; one that does not read, or holds settings that cannot be used, fails naming the file.
/// Design: docs/vaults.md#the-audit-log
/// </summary>
public sealed class ConsoleVaultAudit
{
    /// <summary>The file's path in the configuration repository.</summary>
    public const string FileName = "vault-audit.yaml";

    /// <summary>The file's format.</summary>
    public const string Format = "vault-audit/1";

    private const string Key = "log";

    private static readonly IReadOnlyDictionary<string, GroupConfigKind> Keys = new Dictionary<string, GroupConfigKind> { [Key] = GroupConfigKind.Mapping };

    private readonly GroupConfigFile file;

    /// <summary>The settings in the repository <paramref name="directory"/>; a change is committed by <paramref name="record"/> (the file's path, the message, the author).</summary>
    public ConsoleVaultAudit(string directory, Action<string, string, GitAuthor> record) =>
        file = new GroupConfigFile(directory, FileName, Format, Keys, record, Check);

    /// <summary>The settings in force. Throws <see cref="GroupConfigException"/> when the file does not read.</summary>
    public VaultAuditSettings Read()
    {
        var leaves = file.Mapping(Key);
        return leaves is null ? VaultAuditSettings.Default : Of(leaves);
    }

    private static VaultAuditSettings Of(IReadOnlyDictionary<string, string> leaves) => new(
        leaves.TryGetValue("days", out var days) && int.TryParse(days, out var n) ? n : VaultAuditSettings.DefaultDays,
        leaves.GetValueOrDefault("syslog"), leaves.GetValueOrDefault("syslog_ca"));

    // the file's own check: its leaves are days, syslog and syslog_ca, and together they are settings a host can use
    private static string? Check(string text, string source)
    {
        var (values, problem) = GroupConfigFile.Parse(text, source, Format, Keys);
        if (problem is not null) return problem;
        if (values.GetValueOrDefault(Key) is not IReadOnlyDictionary<string, string> leaves) return null;
        if (leaves.Keys.FirstOrDefault(k => k is not ("days" or "syslog" or "syslog_ca")) is { } unknown)
            return $"{source}: 'log.{unknown}' is not a setting of {Format}. Its settings are days, syslog and syslog_ca.";
        if (leaves.TryGetValue("days", out var days) && !int.TryParse(days, out _)) return $"{source}: 'log.days' is a whole number, and it is '{days}'.";
        return Of(leaves).Problem() is { } wrong ? $"{source}: {wrong}." : null;
    }

    /// <summary>Stores <paramref name="settings"/> in <paramref name="author"/>'s name; settings that cannot be used fail with <see cref="GroupConfigException"/>.</summary>
    public void Save(VaultAuditSettings settings, GitAuthor author)
    {
        if (settings.Problem() is { } problem) throw new GroupConfigException(problem);
        var leaves = new Dictionary<string, string> { ["days"] = settings.Days.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        if (settings.Syslog is { } syslog) leaves["syslog"] = JsonSerializer.Serialize(syslog);
        if (settings.SyslogCa is { } ca) leaves["syslog_ca"] = JsonSerializer.Serialize(ca);
        file.SetMapping(Key, leaves, $"Set the vault audit log's settings ({settings.Days} days{(settings.Syslog is null ? "" : ", copy to " + settings.Syslog)})", author);
    }
}

/// <summary>The input of <c>vault-audit show</c>.</summary>
public sealed record VaultAuditShowInput;

/// <summary>The input of <c>vault-audit set</c>.</summary>
public sealed record VaultAuditSetInput(
    [property: Description("How many days each node keeps its audit log, from 7 to 3650.")] int Days = VaultAuditSettings.DefaultDays,
    [property: Description("The syslog server each node's host sends a copy to, tcp://host:port or tls://host:port; null or empty for none.")] string? Syslog = null,
    [property: Description("The certificate (PEM) a tls:// server's certificate chains to; null or empty for the machine's own authorities.")] string? SyslogCa = null);

/// <summary>The input of <c>vault-audit search</c>.</summary>
public sealed record VaultAuditSearchInput(
    [property: Description("Part of the certificate's suite name (spiffe://suite.example.com/runner/eu/rn1) or common name (runner rn1), in any letter case; empty for every request.")] string? Certificate = null,
    [property: Description("The earliest time, such as 2026-12-29T08:00:00Z; empty for a day before 'to'.")] string? From = null,
    [property: Description("The latest time; empty for now.")] string? To = null,
    [property: Description("The most entries, the newest first; at most 500.")] int Limit = VaultAuditQuery.DefaultEntries);

/// <summary>What <c>vault-audit search</c> found: the node searched, its entries, the newest first, and the nodes it did not search.</summary>
/// <param name="Zone">The zone of the node searched; null when none was.</param>
/// <param name="Node">The machine of the node searched.</param>
/// <param name="Entries">The entries, newest first.</param>
/// <param name="Truncated">True when there were more than were answered.</param>
/// <param name="Problem">Why nothing could be searched, or null.</param>
/// <param name="NotSearched">The machines of the other OpenBao nodes of the policy, whose logs the console cannot search; each keeps its own.</param>
public sealed record VaultAuditSearched(string? Zone, string? Node, IReadOnlyList<VaultAuditEntry> Entries, bool Truncated, string? Problem, IReadOnlyList<string> NotSearched);

/// <summary>
/// The audit logs of the zones' OpenBao nodes as operations: <c>vault-audit show</c> (viewer), <c>set</c> and <c>search</c> (administrator). A search
/// reads the log of the node on the console's own machine, which its host searches (the host API's call <c>vault-audit</c>); the other nodes keep
/// their logs on their own machines, and the answer names them.
/// Design: docs/vaults.md#the-audit-log
/// </summary>
/// <param name="settings">The settings' file; null only to describe the operations with no console running.</param>
/// <param name="ask">Asks the host of the console's machine to search; null when the console runs under no host.</param>
/// <param name="nodes">The machines of the policy's OpenBao nodes.</param>
public sealed class ConsoleVaultAuditOperations(ConsoleVaultAudit? settings, Func<JsonObject, CancellationToken, Task<JsonObject>>? ask = null, Func<IReadOnlyList<string>>? nodes = null)
{
    /// <summary>The call that asks the host of the console's machine, from the environment's host endpoint; null when no host started the console.</summary>
    public static Func<JsonObject, CancellationToken, Task<JsonObject>>? AskFromEnvironment(Func<string, string?>? environment = null) =>
        (environment ?? Environment.GetEnvironmentVariable)(HostApiProtocol.VariableName) is { Length: > 0 } endpoint
            ? (search, ct) => Task.Run(() => HostApiProtocol.SearchVaultAudit(endpoint, search, TimeSpan.FromSeconds(30)), ct)
            : null;

    public Operation<VaultAuditShowInput, VaultAuditSettings> Show => new("vault-audit", "show",
        "Shows how many days each OpenBao node keeps its audit log and the syslog server its host sends a copy to", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(Stored.Read()))
    {
        Needs = [Need.OnServer(OperationRoles.Viewer)],
        Text = Words,
    };

    public Operation<VaultAuditSetInput, VaultAuditSettings> Set => new("vault-audit", "set",
        "Sets how many days each OpenBao node keeps its audit log and the syslog server its host sends a copy to; each node's host applies it within a minute", EffectClass.RepoFilesOnly,
        (caller, input, _) =>
        {
            var chosen = new VaultAuditSettings(input.Days, Empty(input.Syslog), Empty(input.SyslogCa));
            try { Stored.Save(chosen, (ConsoleConfigRepository.Current ?? new ConfigActor(caller.Person, caller.Person)).Author); }
            catch (GroupConfigException ex) { throw new OperationFailedException(ex.Message, ex) { Code = "settings" }; }
            return Task.FromResult(Stored.Read());
        })
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        Text = Words,
    };

    public Operation<VaultAuditSearchInput, VaultAuditSearched> Search => new("vault-audit", "search",
        "Searches the audit log of the OpenBao node on the console's machine by certificate name and time: which certificate read or changed which secret path, when, and whether it was allowed (never a value)",
        EffectClass.OfflineOnly, async (_, input, ct) => await SearchAsync(input, ct))
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        Text = found => found.Problem ?? (found.Entries.Count == 0 ? "No entry." : string.Join('\n', found.Entries.Select(e =>
            $"{e.Time} {(e.Name.Length > 0 ? e.Name : "(no certificate)")} {e.Operation} {e.Path}{(e.Allowed ? "" : " refused")}"))),
    };

    /// <summary>The operations, in the order of the golden list.</summary>
    public IReadOnlyList<Operation> All => [Show, Set, Search];

    private ConsoleVaultAudit Stored => settings ?? throw new InvalidOperationException("The operations describe only; no console runs them.");

    private static string? Empty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private async Task<VaultAuditSearched> SearchAsync(VaultAuditSearchInput input, CancellationToken ct)
    {
        var search = new JsonObject { ["certificate"] = Empty(input.Certificate), ["limit"] = input.Limit };
        foreach (var (name, value) in new[] { ("from", Empty(input.From)), ("to", Empty(input.To)) })
        {
            if (value is null) continue;
            if (!DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at))
                throw new OperationFailedException($"'{name}' is not a time: '{value}'; write it like 2026-12-29T08:00:00Z.") { Code = "time" };
            search[name] = at.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        }
        var all = nodes?.Invoke() ?? [];
        VaultAuditSearched Nothing(string why) => new(null, null, [], false, why, all);
        if (ask is null) return Nothing("No host service runs the console, so there is no vault node's log to search.");
        JsonObject answer;
        try { answer = await ask(search, ct); }
        catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException or TimeoutException)
        {
            // recovery: the screen says why the host answered nothing
            return Nothing(e.Message);
        }
        if (answer["unavailable"] is JsonValue unavailable) return Nothing(unavailable.GetValue<string>());
        var found = answer["audit"]?.Deserialize<VaultAuditFound>(JsonSerializerOptions.Web)
            ?? throw new OperationFailedException("The host service's answer holds no search of the audit log.");
        return new VaultAuditSearched(found.Zone, found.Node, found.Entries, found.Truncated, null,
            [.. all.Where(n => !string.Equals(n, found.Node, StringComparison.OrdinalIgnoreCase))]);
    }

    private static string Words(VaultAuditSettings s) =>
        $"Each node keeps its audit log {s.Days} days" + (s.Syslog is null ? ", with no copy." : $", and its host sends a copy to {s.Syslog}.");
}
