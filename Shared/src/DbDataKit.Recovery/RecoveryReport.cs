using System.Globalization;
using System.Text.Json.Nodes;

namespace DbDataKit.Recovery;

/// <summary>One value a service reads before it reaches its state or the console: a folder, a settings file, a listen address, its state section.</summary>
/// <param name="Name">What it is, in words (<c>data folder</c>).</param>
/// <param name="Value">Its value as the service sees it, or null when it has none.</param>
/// <param name="Note">Where it comes from, or what a person does with it, or null.</param>
public sealed record RecoveryItem(string Name, string? Value, string? Note = null);

/// <summary>One key or certificate a service holds or depends on, with what is known of it on that server.</summary>
/// <param name="Kind">The kind (<see cref="RecoveryKeys"/>), whose definition says what it protects and what losing it costs.</param>
/// <param name="Name">Which one, in words, such as <c>the Gateway's certificate for its host names</c>.</param>
/// <param name="Where">The file or folder it is kept in, or the secret's name.</param>
/// <param name="Protection">How it is kept at rest, in words, or null.</param>
/// <param name="Rotated">When it was made or last rotated (a certificate: the start of its validity), or null when that is not known.</param>
/// <param name="Expires">When it expires, or null when it does not.</param>
/// <param name="Covered">Whether a backup this server makes covers it: true or false when the server can tell, null when it cannot (an export made by hand).</param>
/// <param name="Note">What else a person needs to know about it on this server, or null.</param>
public sealed record RecoveryKey(string Kind, string Name, string? Where, string? Protection = null, DateTimeOffset? Rotated = null, DateTimeOffset? Expires = null, bool? Covered = null, string? Note = null);

/// <summary>One piece of configuration a service keeps, with its files.</summary>
/// <param name="Kind">The kind (<see cref="RecoveryConfigKinds"/>).</param>
/// <param name="Name">Which one, in words.</param>
/// <param name="Paths">The files and folders, as the service sees them.</param>
/// <param name="Commit">The commit of the console's configuration repository the files are a copy of, or null.</param>
/// <param name="Note">What else a person needs to know, or null.</param>
public sealed record RecoveryConfig(string Kind, string Name, IReadOnlyList<string> Paths, string? Commit = null, string? Note = null);

/// <summary>A service's state database and its backup.</summary>
/// <param name="Engine">The engine (<c>postgres</c>, <c>sqlserver</c>), or null when none is named.</param>
/// <param name="Connection">The connection with its password masked, or null.</param>
/// <param name="From">Where the service read it: its settings file, its variables or the host.</param>
/// <param name="Modules">The modules the service keeps there.</param>
/// <param name="BackupDirectory">The folder <c>state.housekeeping.backup_directory</c> names, or null when no snapshot is written.</param>
/// <param name="BackupEveryHours">How often a snapshot is written.</param>
/// <param name="BackupKeep">How many snapshots are kept.</param>
/// <param name="LastBackup">When the last snapshot started, or null when none was taken.</param>
/// <param name="LastBackupOutcome">How the last snapshot ended (<c>succeeded</c>, <c>failed</c>, ...), or null.</param>
/// <param name="Problem">Why part of this could not be read, or why no snapshot is written although a folder is named; null when nothing is wrong.</param>
/// <param name="LastBackupFailure">Why the last snapshot failed or was refused (not enough free space, say), or null.</param>
public sealed record RecoveryState(string? Engine, string? Connection, string? From, IReadOnlyList<string> Modules, string? BackupDirectory, double? BackupEveryHours, int? BackupKeep,
    DateTimeOffset? LastBackup, string? LastBackupOutcome, string? Problem = null, string? LastBackupFailure = null);

/// <summary>
/// What one service reports of what restoring it depends on: the values it reads before anything else, its keys and certificates, its configuration
/// and its state database with its backup. Under the host service it carries the host's report of the machine and of this service (the host API's
/// call <c>config</c>), so a file's place on the machine is known too. <c>GET /api/v1/recovery</c> answers it; the console's restore screens read it.
/// Design: docs/configuration.md#the-consoles-restore-screens
/// </summary>
public sealed record RecoveryReport(string Service, string Product, string Version, string? InstanceId, string Machine, DateTimeOffset ReportedAt,
    IReadOnlyList<RecoveryItem> Bootstrap, JsonObject? Host, string? HostProblem, IReadOnlyList<RecoveryKey> Keys, IReadOnlyList<RecoveryConfig> Configuration, RecoveryState? State)
{
    /// <summary>The report as the call answers it.</summary>
    public JsonObject ToJson()
    {
        var machine = HostService();
        return new JsonObject
        {
            ["service"] = Service,
            ["product"] = Product,
            ["version"] = Version,
            ["instance_id"] = InstanceId,
            ["machine"] = Machine,
            ["reported_at"] = Time(ReportedAt),
            ["bootstrap"] = new JsonArray([.. Bootstrap.Select(i => (JsonNode)new JsonObject { ["name"] = i.Name, ["value"] = i.Value, ["note"] = i.Note })]),
            ["host"] = Host?.DeepClone(),
            ["host_problem"] = HostProblem,
            ["keys"] = new JsonArray([.. Keys.Select(k => (JsonNode)new JsonObject
            {
                ["kind"] = k.Kind, ["name"] = k.Name, ["where"] = k.Where, ["machine_path"] = OnMachine(k.Where, machine), ["protection"] = k.Protection,
                ["rotated"] = Time(k.Rotated), ["expires"] = Time(k.Expires), ["covered"] = k.Covered, ["note"] = k.Note,
            })]),
            ["configuration"] = new JsonArray([.. Configuration.Select(c => (JsonNode)new JsonObject
            {
                ["kind"] = c.Kind, ["name"] = c.Name,
                ["paths"] = new JsonArray([.. c.Paths.Select(p => (JsonNode)new JsonObject { ["path"] = p, ["machine_path"] = OnMachine(p, machine) })]),
                ["commit"] = c.Commit, ["note"] = c.Note,
            })]),
            ["state"] = State is null ? null : new JsonObject
            {
                ["engine"] = State.Engine, ["connection"] = State.Connection, ["from"] = State.From,
                ["modules"] = new JsonArray([.. State.Modules.Select(m => (JsonNode)m)]),
                ["backup"] = new JsonObject
                {
                    ["directory"] = State.BackupDirectory, ["machine_path"] = OnMachine(State.BackupDirectory, machine), ["every_hours"] = State.BackupEveryHours, ["keep"] = State.BackupKeep,
                    ["last"] = Time(State.LastBackup), ["last_outcome"] = State.LastBackupOutcome, ["last_failure"] = State.LastBackupFailure,
                },
                ["problem"] = State.Problem,
            },
        };
    }

    // this service's part of the host's report: its host folder and volume, which is how a path in the container is found on the machine
    private JsonObject? HostService() =>
        Host?["services"] is JsonArray services ? services.OfType<JsonObject>().FirstOrDefault(s => s["service"]?.GetValue<string>() == Service) : null;

    /// <summary>
    /// Where <paramref name="path"/>, as the service in its container sees it, is on the machine: under the service's host folder for <c>/data</c>, in its
    /// container volume for <c>/volume</c>. Null outside a host, or for a path in neither.
    /// </summary>
    public static string? OnMachine(string? path, JsonObject? hostService)
    {
        if (path is null || hostService is null) return null;
        foreach (var (mount, target) in new[] { ("data_mount", "host_folder"), ("volume_mount", "volume") })
        {
            if (hostService[mount]?.GetValue<string>() is not { Length: > 0 } inside || hostService[target]?.GetValue<string>() is not { Length: > 0 } outside) continue;
            var prefix = inside.TrimEnd('/');
            if (path == prefix) return target == "volume" ? $"volume {outside}" : outside;
            if (path.StartsWith(prefix + "/", StringComparison.Ordinal))
                return target == "volume" ? $"volume {outside}: {path[(prefix.Length + 1)..]}" : outside.TrimEnd('/') + path[prefix.Length..];
        }
        return null;
    }

    private static string? Time(DateTimeOffset? at) => at?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}
