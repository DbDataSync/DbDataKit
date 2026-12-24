using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using DbDataKit.Recovery;
using DbDataKit.Secrets.Store;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Server;

/// <summary>
/// What restoring the suite depends on, for the console's restore screens: the console's own report, built here, and each server's
/// (<c>GET /api/v1/recovery</c>), read through the relay as the signed-in person. The last report of each server is kept in the console's volume
/// (<c>recovery/&lt;instance id&gt;.json</c>), so a server that does not answer is shown with what it last said and when, also after the console restarts.
/// Design: docs/configuration.md#the-consoles-restore-screens
/// </summary>
public sealed class ConsoleRecovery(ConsoleSettings settings, X509Certificate2 certificate, ConsoleInstances instances, ConsoleRelay relay, EncryptedFileSecretStore store, StateDatabase state, TimeProvider? clock = null, ILogger<ConsoleRecovery>? logger = null)
{
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly ILogger log = logger ?? NullLogger<ConsoleRecovery>.Instance;
    private readonly ConcurrentDictionary<string, JsonObject> last = new();

    /// <summary>The console's configuration repository, whose newest commit the console's own report names; null when the console runs without one.</summary>
    public ConsoleConfigRepository? Config { get; init; }

    /// <summary>Where each server's copy of its part of the central configuration stands, shown beside its report; null when the console sends no parts.</summary>
    public ConsoleConfigDistribution? Distribution { get; init; }

    /// <summary>The folder the last report of each server is kept in.</summary>
    public string Folder => Path.Combine(settings.Volume, DbDataKit.Recovery.RecoveryFiles.ConsoleRecoveryFolder);

    /// <summary>What the console's own report is built from.</summary>
    public RecoverySources Sources()
    {
        var resolved = settings.State is null ? ConsoleState.Resolve(settings.Directory) : null;
        var dataProtection = Path.Combine(settings.Volume, DbDataKit.Recovery.RecoveryFiles.ConsoleDataProtectionFolder);
        return new RecoverySources
        {
            Service = DbDataKit.Hosting.Startup.SuiteServices.Console.Program["dbdatakit-".Length..],
            Product = ConsoleSettings.Product,
            Version = ConsoleHost.Version,
            DataFolder = settings.Directory,
            Volume = settings.Volume,
            SettingsFile = settings.SettingsPath,
            Listen = [.. (settings.ListenAll.Count > 0 ? settings.ListenAll : [settings.Listen]).Select(u => u.ToString())],
            Certificates = [new("its certificate", Path.Combine(settings.Volume, DbDataKit.Hosting.Certificates.DirectoryCertificate.PfxFileName), () => certificate)],
            State = settings.State ?? resolved!.Settings,
            StateFrom = settings.State is null ? resolved!.Sources.Connection.ToString() : $"file {settings.SettingsPath}",
            StateDatabase = state,
            RunsService = ConsoleState.ServiceId,
            Modules = [.. ConsoleState.Modules.Select(m => m.Name)],
            Store = _ => Task.FromResult<ISecretAdmin?>(store),
            SecretKeys =
            [
                (RecoveryKeys.ConsoleSigningKey, "its signing key", ConsoleKeyStore.Name.ToString()),
                (RecoveryKeys.ConsolePublisherKey, "its publisher key", ConsolePublisherKeyStore.Name.ToString()),
                (RecoveryKeys.SuiteAuthority, "the suite's issuing and policy keys, which the signer in its process holds", DbDataKit.Signer.SuiteSigner.AuthorityName.ToString()),
                (RecoveryKeys.SuiteAuthority, "the key of its own suite certificate", DbDataKit.Trust.SecretStoreSuiteKeys.Name.ToString()),
            ],
            MoreKeys = async ct =>
            {
                var keys = new List<RecoveryKey>();
                // the copy of each group's key the console keeps: a Runner group's key cannot be had back from anywhere else
                foreach (var held in await store.ListInfoAsync(ConsoleGroupKeyRing.KeyPrefix, ct))
                    keys.Add(new RecoveryKey(RecoveryKeys.GroupKey, $"its copy of the key of the group {held.Name.ToString()[ConsoleGroupKeyRing.KeyPrefix.Length..]}", held.Name.ToString(),
                        "a secret in the console's own store", held.Updated));
                // its client secret at the identity home: made when the first Gateway joins it, so a console without a home has none to list
                foreach (var held in await store.ListInfoAsync(ConsoleHome.ClientSecret, ct))
                    if (held.Name.ToString() == ConsoleHome.ClientSecret)
                        keys.Add(new RecoveryKey(RecoveryKeys.ConsoleIdentityClientSecret, "its client secret at the identity home", held.Name.ToString(), "a secret in the console's own store", held.Updated));
                var files = Directory.Exists(dataProtection) ? new DirectoryInfo(dataProtection).GetFiles("*.xml") : [];
                keys.Add(new RecoveryKey(RecoveryKeys.ConsoleDataProtection, "the framework's key ring", dataProtection, "files in the console's volume",
                    files.Length == 0 ? null : new DateTimeOffset(files.Max(f => f.LastWriteTimeUtc), TimeSpan.Zero), null, null,
                    files.Length == 0 ? "No key has been made yet: nobody signed in through an identity home." : null));
                return keys;
            },
            Configuration = () =>
            [
                new(RecoveryConfigKinds.ConfigRepository, "its configuration repository", [.. ConsoleConfigRepository.Kept.Select(p => Path.Combine(settings.Volume, p))],
                    Config?.History(null, 1) is [var newest, ..] ? newest.Sha : null),
                new(RecoveryConfigKinds.Instances, "the servers it manages", [settings.InstancesPath]),
            ],
            Bootstrap = [new("address people open", settings.Public.ToString(), "passkeys are bound to its host name")],
            HostEndpoint = Environment.GetEnvironmentVariable(HostApiProtocol.VariableName),
            Log = log,
        };
    }

    /// <summary>
    /// Every server's report: the console's first, then each registered server's, read now. A server that does not answer, or answers with an error,
    /// is shown with the reason and its last report, marked stale.
    /// </summary>
    public async Task<JsonObject> AllAsync(CancellationToken ct)
    {
        var servers = new JsonArray();
        var own = await RecoveryReports.BuildAsync(Sources(), clock, ct);
        servers.Add(new JsonObject { ["id"] = "", ["name"] = "this console", ["product"] = ConsoleSettings.Product, ["reachable"] = true, ["stale"] = false, ["problem"] = null, ["report"] = own.ToJson() });
        var others = await Task.WhenAll(instances.All().Select(instance => ServerAsync(instance, ct)));
        var copies = (Distribution?.Statuses() ?? []).ToDictionary(c => c.Server, StringComparer.Ordinal);
        foreach (var other in others)
        {
            other["config_copy"] = copies.TryGetValue(other["id"]!.GetValue<string>(), out var copy) ? CopyOf(copy) : null;
            servers.Add(other);
        }
        return new JsonObject
        {
            ["checked_at"] = clock.GetUtcNow().ToString("O", CultureInfo.InvariantCulture),
            ["catalog"] = Catalog(),
            ["servers"] = servers,
        };
    }

    /// <summary>The definitions the screens show beside each server's items: every kind of key and certificate, and of configuration.</summary>
    public static JsonObject Catalog() => new()
    {
        ["keys"] = new JsonArray([.. RecoveryKeys.All.Select(k => (JsonNode)new JsonObject
        {
            ["id"] = k.Id, ["title"] = k.Title, ["protects"] = k.Protects, ["kept"] = k.Kept, ["made"] = k.Made, ["rotates"] = k.Rotates, ["expires"] = k.Expires, ["lost"] = k.Lost,
        })]),
        ["configuration"] = new JsonArray([.. RecoveryConfigKinds.All.Select(c => (JsonNode)new JsonObject
        {
            ["id"] = c.Id, ["title"] = c.Title, ["holds"] = c.Holds, ["central"] = c.Central, ["backed_up_by"] = c.BackedUpBy,
        })]),
        ["backup_kinds"] = new JsonArray([.. RecoveryFiles.Kinds.Select(k => (JsonNode)new JsonObject { ["id"] = k.Id, ["title"] = k.Title, ["backed_up_by"] = k.BackedUpBy })]),
        ["files"] = new JsonArray([.. RecoveryFiles.All.Select(f => (JsonNode)new JsonObject
        {
            ["owner"] = f.Owner, ["place"] = Place(f.Place), ["path"] = f.Path, ["kind"] = f.Kind, ["holds"] = f.Holds, ["why"] = f.Why,
        })]),
    };

    // the place as the screens name it
    private static string Place(RecoveryPlace place) => place switch
    {
        RecoveryPlace.DataFolder => "data folder",
        RecoveryPlace.Volume => "volume",
        _ => "host folder",
    };

    /// <summary>
    /// Where a server's copy of its part of the central configuration stands, as the console last found it: the newest commit of its part, the commit it
    /// holds, whether it is behind, and what holds it back (a conflict, a secret's value) until a person acts on the History page.
    /// </summary>
    private static JsonObject CopyOf(ServerConfigCopy copy) => new()
    {
        ["keeps_copy"] = copy.KeepsCopy,
        ["expected"] = copy.Expected,
        ["held"] = copy.Held,
        ["behind"] = copy.Behind,
        ["checked_at"] = copy.CheckedAt?.ToString("O", CultureInfo.InvariantCulture),
        ["problem"] = copy.Problem,
        ["block"] = copy.Block is { } block ? new JsonObject { ["kind"] = block.Kind, ["message"] = block.Message } : null,
    };

    private async Task<JsonObject> ServerAsync(RegisteredInstance instance, CancellationToken ct)
    {
        var row = new JsonObject { ["id"] = instance.InstanceId, ["name"] = instance.Name, ["address"] = instance.Url.ToString() };
        var status = await instances.StatusAsync(instance, ct);
        row["product"] = status.Product;
        string? problem = null;
        JsonObject? report = null;
        if (!status.Reachable) problem = $"It does not answer: {status.Problem ?? "no answer"}.";
        else
        {
            var (code, body) = await relay.CallAsync(instance, HttpMethod.Get, RecoveryEndpoint.Path, null, ct);
            if (code == 200 && body is JsonObject answer) report = answer;
            else if (code == 404) problem = $"{status.Product ?? "This server"} {status.Version} does not report what restoring it depends on: upgrade it to this release.";
            else problem = $"It refused the report ({code}): {body?["error"]?.GetValue<string>() ?? "no answer"}.";
        }

        if (report is not null)
        {
            Keep(instance.InstanceId, report);
            row["reachable"] = true;
            row["stale"] = false;
            row["report"] = report;
        }
        else
        {
            var kept = Kept(instance.InstanceId);
            row["reachable"] = status.Reachable;
            row["stale"] = kept is not null;
            row["report"] = kept;
        }
        row["problem"] = problem;
        return row;
    }

    private void Keep(string id, JsonObject report)
    {
        last[id] = (JsonObject)report.DeepClone();
        try
        {
            Directory.CreateDirectory(Folder);
            var path = Path.Combine(Folder, FileName(id));
            File.WriteAllText(path + ".tmp", report.ToJsonString());
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // recovery: the report is still shown; only a restart of the console forgets it
            log.LogWarning(ex, "The last recovery report of {Instance} could not be kept in {Folder}", id, Folder);
        }
    }

    private JsonObject? Kept(string id)
    {
        if (last.TryGetValue(id, out var held)) return (JsonObject)held.DeepClone();
        try
        {
            var path = Path.Combine(Folder, FileName(id));
            if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject read) return null;
            last[id] = read;
            return (JsonObject)read.DeepClone();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // recovery: no last report is shown
            log.LogWarning(ex, "The last recovery report of {Instance} could not be read from {Folder}", id, Folder);
            return null;
        }
    }

    // an instance id is letters, digits and dashes; anything else is left out of the file's name
    private static string FileName(string id) => new string([.. id.Where(c => char.IsAsciiLetterOrDigit(c) || c == '-')]) + ".json";
}

/// <summary>
/// The console's restore screens' data: <c>GET /api/recovery</c> is every server's report of what restoring it depends on, with the definitions of
/// each kind of key and configuration. Administrators only, by the fallback policy: it names files, folders and secrets.
/// </summary>
[ApiController]
[Route("api/recovery")]
public sealed class RecoveryController(ConsoleRecovery recovery) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> All(CancellationToken cancellationToken) => Content((await recovery.AllAsync(cancellationToken)).ToJsonString(), "application/json");
}
