using System.Text.Json.Nodes;

namespace DbDataKit.Host.Tests;

/// <summary>
/// The host's report of the machine and its services (the host API's call <c>config</c>): the console's container is told of every service, any other
/// of the machine and its own service, and the report names files, folders and settings, never a key or a password.
/// </summary>
public sealed class HostConfigReportTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("hcr-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private const string Image = "ghcr.io/example/dbdatakit-{0}@sha256:1111111111111111111111111111111111111111111111111111111111111111";

    private (HostSettings Settings, string Path) Settings()
    {
        var path = Path.Combine(root, "host.yaml");
        File.WriteAllText(path, $"""
            schema: host/1
            folders: {root}
            services:
              console:
                image: {string.Format(System.Globalization.CultureInfo.InvariantCulture, Image, "console")}
                publish: [7800]
              runner:
                image: {string.Format(System.Globalization.CultureInfo.InvariantCulture, Image, "runner")}
            state:
              engine: postgres
              image: postgres@sha256:8888888888888888888888888888888888888888888888888888888888888888

            """);
        return (HostSettingsFile.Load(path), path);
    }

    private HostApi Api()
    {
        var (settings, path) = Settings();
        return new HostApi(_ => new byte[32]) { Config = only => HostConfigReport.For(settings, path, only, new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero)) };
    }

    private static IEnumerable<string?> ServicesOf(JsonObject answer) => answer["services"]!.AsArray().Select(s => s!["service"]!.GetValue<string>());

    [Fact]
    public void The_console_is_told_of_every_service_and_another_of_its_own()
    {
        var api = Api();
        Assert.Equal(["console", "runner"], ServicesOf(api.Answer("console", """{"api":2,"call":"config"}""")));
        Assert.Equal(["runner"], ServicesOf(api.Answer("runner", """{"api":2,"call":"config"}""")));
        Assert.Empty(ServicesOf(api.Answer("gateway", """{"api":2,"call":"config"}""")));
        Assert.NotNull(new HostApi(_ => new byte[32]).Answer("runner", """{"api":2,"call":"config"}""")["unavailable"]);
    }

    [Fact]
    public void The_report_names_the_machine_s_files_and_each_service_s_folders_and_no_secret()
    {
        var (settings, path) = Settings();
        var report = HostConfigReport.For(settings, path, ["runner"], new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero));
        var machine = report["machine"]!;
        Assert.Equal(path, machine["settings_file"]!.GetValue<string>());
        Assert.Equal(Path.Combine(root, "host-keys"), machine["master_key"]!["folder"]!.GetValue<string>());
        Assert.Equal("2026-12-01T10:00:00.0000000+00:00", machine["master_key"]!["rotated"]!.GetValue<string>());
        Assert.Equal(Path.Combine(root, "rollback"), machine["rollback_folder"]!.GetValue<string>());
        Assert.Equal(HostStateDatabase.ContainerConnection, machine["state"]!["connection"]!.GetValue<string>());
        var runner = report["services"]![0]!;
        Assert.Equal(Path.Combine(root, "runner"), runner["host_folder"]!.GetValue<string>());
        Assert.Equal("/data", runner["data_mount"]!.GetValue<string>());
        Assert.Equal("/volume", runner["volume_mount"]!.GetValue<string>());
        Assert.DoesNotContain("password", report.ToJsonString(), StringComparison.OrdinalIgnoreCase);

        var text = HostConfigReport.Text(report);
        Assert.StartsWith($"machine\n  settings file           {path}\n", text, StringComparison.Ordinal);
        Assert.Contains("\nrunner\n  image                   ghcr.io/example/dbdatakit-runner@sha256:", text, StringComparison.Ordinal);
        Assert.Contains("  published ports         (none)\n", text, StringComparison.Ordinal);
    }
}
