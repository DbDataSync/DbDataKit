using System.Text.Json.Nodes;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using DbDataKit.State;
using DbDataKit.State.Engines.Housekeeping;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Recovery;

/// <summary>
/// Builds a service's <see cref="RecoveryReport"/> from what it tells (<see cref="RecoverySources"/>): the parts every service has are read the same way
/// here, so the console sees each server alike. Nothing here reads a secret's value or a key: a key ring is described by its files, a secret by its date.
/// A part that cannot be read is reported with the reason, and the rest of the report still comes.
/// Design: docs/configuration.md#the-consoles-restore-screens
/// </summary>
public static class RecoveryReports
{
    /// <summary>How long a report waits for the host's endpoint to answer.</summary>
    public static readonly TimeSpan HostWait = TimeSpan.FromSeconds(5);

    public static async Task<RecoveryReport> BuildAsync(RecoverySources sources, TimeProvider? clock = null, CancellationToken ct = default)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        JsonObject? host = null;
        string? hostProblem = null;
        if (sources.HostEndpoint is { Length: > 0 } endpoint)
        {
            try
            {
                host = sources.AskHost is { } ask ? ask(endpoint) : HostApiProtocol.GetConfig(endpoint, HostWait);
            }
            catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or IOException or TimeoutException or System.Net.Sockets.SocketException)
            {
                // recovery: the report shows the problem
                hostProblem = $"The host service did not report the machine: {ex.Message}";
                sources.Log?.LogWarning(ex, "The host service did not report the machine to {Service}", sources.Service);
            }
        }

        return new RecoveryReport(sources.Service, sources.Product, sources.Version, sources.InstanceId, Environment.MachineName, now,
            Bootstrap(sources), host, hostProblem, await KeysAsync(sources, ct), Configuration(sources), State(sources));
    }

    private static List<RecoveryItem> Bootstrap(RecoverySources sources)
    {
        var items = new List<RecoveryItem>
        {
            new("data folder", sources.DataFolder, "the settings file, the join request until the join, and the startup logs"),
            new("volume", sources.Volume, sources.Volume == sources.DataFolder ? "the same folder as the data folder" : "the secret store, the key ring, the certificate and the caches"),
            new("settings file", sources.SettingsFile),
        };
        if (sources.Listen.Count > 0) items.Add(new("listen", string.Join(", ", sources.Listen)));
        if (sources.State is { } state)
            items.Add(new("state section", $"{state.EngineId}: {ConnectionStringReferences.Mask(state.ConnectionString)}", sources.StateFrom));
        items.Add(new("host service", sources.HostEndpoint is { Length: > 0 } ? sources.HostEndpoint : null,
            sources.HostEndpoint is { Length: > 0 } ? "the service runs in a container the host service started" : "the service runs outside the host service"));
        items.AddRange(sources.Bootstrap);
        return items;
    }

    private static async Task<List<RecoveryKey>> KeysAsync(RecoverySources sources, CancellationToken ct)
    {
        var keys = new List<RecoveryKey>();
        var underHost = sources.HostEndpoint is { Length: > 0 };
        if (sources.KeyRing)
        {
            var external = (sources.Environment ?? System.Environment.GetEnvironmentVariable)(SecretKeyOptions.KeyFileVariable);
            if (!string.IsNullOrWhiteSpace(external))
                keys.Add(new RecoveryKey(RecoveryKeys.ServiceKeyRing, "the key of its secret store", external, "a key file the platform gives", null, null, null,
                    $"Named by {SecretKeyOptions.KeyFileVariable}: the platform keeps and backs it up."));
            else
            {
                var folder = SecretKeys.KeyRingDirectory(sources.Volume);
                var active = Directory.Exists(folder) ? new KeyRing(folder).DescribeActive() : null;
                keys.Add(new RecoveryKey(RecoveryKeys.ServiceKeyRing, "the key ring of its secret store", folder, active?.Protection, active?.ActiveSince, null, underHost ? null : false,
                    active is null ? "The key ring has no active key, or its files cannot be read here."
                    : underHost ? "A copy of the volume, taken while the service is stopped, is its backup; it opens only on a host that holds the same master key or its import."
                    : "Nothing here records a backup of it: `secret key-backup <file>` writes one."));
            }
        }

        foreach (var certificate in sources.Certificates)
        {
            var current = certificate.Current();
            keys.Add(new RecoveryKey(RecoveryKeys.ServiceCertificate, certificate.Name, certificate.Path, "a PFX whose password is in the service's own store",
                current is null ? null : new DateTimeOffset(current.NotBefore.ToUniversalTime(), TimeSpan.Zero),
                current is null ? null : new DateTimeOffset(current.NotAfter.ToUniversalTime(), TimeSpan.Zero), null,
                current is null ? "The service presents no certificate." : $"Thumbprint {current.Thumbprint}."));
        }

        if (sources.SecretKeys.Count > 0)
        {
            IReadOnlyList<SecretInfo> held = [];
            string? problem = null;
            try
            {
                if (sources.Store is not null && await sources.Store(ct) is { } store) held = await store.ListInfoAsync("", ct);
            }
            catch (Exception ex) when (ex is SecretStoreException or IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
            {
                // recovery: the report shows the problem
                problem = $"The service's store could not be read: {ex.Message}";
                sources.Log?.LogWarning(ex, "The store of {Service} could not be read for its recovery report", sources.Service);
            }
            foreach (var (kind, name, secret) in sources.SecretKeys)
            {
                var info = held.FirstOrDefault(h => string.Equals(h.Name.ToString(), secret, StringComparison.OrdinalIgnoreCase));
                keys.Add(new RecoveryKey(kind, name, secret, "a secret in the service's own store", info?.Updated, null, null,
                    problem ?? (info is null ? "The service's store does not hold it." : null)));
            }
        }

        // the state login's password, named by reference in the state section: its secret's name, never its value
        foreach (var reference in ConnectionStringReferences.Find(sources.State?.ConnectionString))
            keys.Add(new RecoveryKey(RecoveryKeys.StateLoginPassword, "the password of its state login", reference.Reference.ToString(),
                reference.Reference.Kind switch { SecretRefKind.Secret => "a secret in the service's own store", SecretRefKind.Env => "an environment variable", SecretRefKind.File => "a file", SecretRefKind.Vault => "a secret in a vault connection", _ => "DPAPI" }));

        if (sources.MoreKeys is not null) keys.AddRange(await sources.MoreKeys(ct));
        return keys;
    }

    private static List<RecoveryConfig> Configuration(RecoverySources sources)
    {
        var config = new List<RecoveryConfig> { new(RecoveryConfigKinds.SettingsFile, "its settings file", [sources.SettingsFile]) };
        if (sources.StateFrom is { } from && from.Contains("DBDATAKIT_STATE_", StringComparison.Ordinal))
            config.Add(new RecoveryConfig(RecoveryConfigKinds.StateVariables, "its state variables", [from]));
        if (sources.Configuration is not null) config.AddRange(sources.Configuration());
        return config;
    }

    private static RecoveryState? State(RecoverySources sources)
    {
        if (sources.State is not { } state) return null;
        var housekeeping = state.Housekeeping;
        var plan = sources.Backup?.Invoke()
                   ?? new BackupPlan(housekeeping.BackupDirectoryIn(sources.BackupBase ?? sources.DataFolder), housekeeping.BackupEvery, housekeeping.BackupKeep, BackupPlan.FromSettings);
        var folder = plan.Folder;
        StoredRun? last = null;
        var problem = plan.Problem;
        if (sources.StateDatabase is { } database && sources.RunsService is { } service)
        {
            try
            {
                last = new RunStore(database, service).LastRun(StateHousekeeping.BackupJobId);
            }
            catch (Exception ex) when (ex is System.Data.Common.DbException or InvalidOperationException)
            {
                // recovery: the report shows the problem
                problem = $"The state's record of its backups could not be read: {ex.Message}";
                sources.Log?.LogWarning(ex, "The state backups of {Service} could not be read for its recovery report", sources.Service);
            }
        }

        return new RecoveryState(state.EngineId, ConnectionStringReferences.Mask(state.ConnectionString), sources.StateFrom, sources.Modules,
            folder, folder is null ? null : plan.Every.TotalHours, folder is null ? null : plan.Keep,
            last?.Run.Started, last is null ? null : DbDataKit.Monitoring.RunOutcomeNames.Of(last.Run.Outcome), problem, last?.Run.Failure?.Message);
    }
}
