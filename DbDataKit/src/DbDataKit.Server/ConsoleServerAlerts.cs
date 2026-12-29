using DbDataKit.Delivery;
using DbDataKit.Trust;

namespace DbDataKit.Server;

/// <summary>
/// Keeps the folder <c>alerting/</c> in each Runner's and Gateway's configuration folder (<see cref="ServerAlertFolder"/>) in line with the console's alert rules, delivery channels and
/// connections, so those servers send their own alerts while the console is down. The folder holds only what the rules that are on name, and nothing while no rule of the server's kinds is on.
/// Secrets are never copied: a connection's file holds the references, and the server reads them.
/// Design: docs/alerts.md#what-a-runner-and-a-gateway-keep
/// </summary>
public sealed class ConsoleServerAlerts(ConsoleConfigRepository config, ConsoleInstances instances, ConsoleSettings settings, ConsoleBindings bindings, ConsoleConnections connections,
    ILogger<ConsoleServerAlerts> log)
{
    private readonly object _lock = new();
    private readonly ConsoleAlertRules rules = new(settings.Volume);

    /// <summary>
    /// Writes the folder of every registered Runner and Gateway and commits what changed; a server that joined since the last change gets its folder here. Called before each pass of the
    /// configuration's distribution. While the rules or the bindings do not read, the servers keep what they have.
    /// </summary>
    public void KeepCopies()
    {
        lock (_lock)
        {
            var read = rules.Read();
            var bound = bindings.Read().Result;
            if (read is not { Ok: true, Rules: { } listed } || bound.Bindings is not { } set)
            {
                log.LogWarning("The servers' alert settings are left as they are: {Problem}", read.Problem ?? $"{bindings.File} does not read");
                return;
            }

            var written = new List<string>();
            foreach (var server in instances.All().Where(i => i.Kind is SuiteKinds.Runner or SuiteKinds.Gateway))
            {
                var kinds = server.Kind == SuiteKinds.Runner ? ServerAlertFolder.RunnerKinds : ServerAlertFolder.GatewayKinds;
                var wanted = ServerAlertFolder.Copy(listed, set, name => ConsoleConnections.IsName(name) && File.Exists(connections.FileOf(name)) ? File.ReadAllText(connections.FileOf(name)) : null, kinds);
                written.AddRange(Write(Path.Combine(config.Directory, ConsoleConfigRepository.ServersFolder.TrimEnd('/'), server.InstanceId), wanted));
            }

            if (written.Count > 0) config.Commit(written, "Copy the alert settings into the servers' configuration folders", ConfigActor.Console);
        }
    }

    // the files of one server's folder made to be the wanted ones; returns the paths that changed, deleted ones included
    private static List<string> Write(string server, IReadOnlyDictionary<string, string> wanted)
    {
        var changed = new List<string>();
        var folder = Path.Combine(server, ServerAlertFolder.Folder.TrimEnd('/'));
        var keep = wanted.ToDictionary(f => Path.Combine(server, f.Key.Replace('/', Path.DirectorySeparatorChar)), f => f.Value, StringComparer.Ordinal);
        foreach (var file in Directory.Exists(folder) ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories) : [])
        {
            if (keep.ContainsKey(file)) continue;
            File.Delete(file);
            changed.Add(file);
        }

        foreach (var (file, text) in keep)
        {
            if (File.Exists(file) && File.ReadAllText(file) == text) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
            changed.Add(file);
        }

        return changed;
    }
}
