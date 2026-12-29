using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Server.Management;
using Microsoft.Extensions.Configuration;

namespace DbDataGateway.Tests.Config;

/// <summary>Counts the inotify instances of this process, so it runs with no other test beside it.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WatcherCountCollection
{
    public const string Name = "watcher count";
}

/// <summary>
/// Whoever reads a configuration folder once lets go of it: the folder's provider watches it, and on Linux each watcher left open is one of the inotify instances a user has (128 by default), after which no file can be watched.
/// </summary>
[Collection(WatcherCountCollection.Name)]
public sealed class ConfigWatcherReleaseTests
{
    private static int Watchers() => Directory.EnumerateFileSystemEntries("/proc/self/fd")
        .Count(fd => new FileInfo(fd).LinkTarget?.Contains("inotify", StringComparison.Ordinal) == true);

    [Fact]
    public void Checking_files_config_check_and_a_refused_start_leave_no_watcher_open()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "inotify instances are counted on Linux.");
        using var good = TempConfig.Create(("server.yaml", "schemaVersion: 2\n"));
        using var bad = TempConfig.Create(("config/server.yaml", "flightsql: { listen: https://127.0.0.1:70000 }\n"));
        var served = new GatewayManagement(new ConfigurationBuilder().Build(), good.Directory, "gateway-1", "test");
        var files = new Dictionary<string, string> { ["server.yaml"] = "schemaVersion: 2\n" };
        var before = Watchers();

        for (var i = 0; i < 20; i++)
        {
            Assert.Equal(200, served.ValidateFiles(files).Status);
            served.CheckPart(files);
            Assert.Equal(0, ConfigCommand.Run(["check", "--file", good.Directory], TextWriter.Null, TextWriter.Null));
            Assert.Throws<GatewayConfigException>(() => GatewayHost.Build([$"--Gateway:DataDirectory={bad.Directory}"]));
        }

        // a disposed watcher closes its instance on its own thread, a moment later; a finalizer may close one an earlier test left, so fewer than before is fine
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (Watchers() > before && waited.Elapsed < TimeSpan.FromSeconds(30)) Thread.Sleep(100);
        Assert.InRange(Watchers(), 0, before);
    }
}
