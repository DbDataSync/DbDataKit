using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using DbDataKit.Secrets.Store;
using DbDataKit.State;

namespace DbDataKit.Recovery.Tests;

/// <summary>
/// A service's report of what restoring it depends on, built from what it tells (<see cref="RecoveryReports"/>): its folders, keys, certificates,
/// configuration and state, each path also where it is on the machine under the host, and nothing that is a key or a password.
/// </summary>
public sealed class RecoveryReportsTests : IDisposable
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;
    private readonly string root = Directory.CreateTempSubdirectory("recovery-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private static readonly JsonObject Host = new()
    {
        ["machine"] = new JsonObject { ["name"] = "srv-1", ["settings_file"] = "/etc/dbdatakit/host.yaml" },
        ["services"] = new JsonArray(new JsonObject
        {
            ["service"] = "runner", ["host_folder"] = "/etc/dbdatakit/runner", ["data_mount"] = "/data", ["volume"] = "dbdatakit-runner", ["volume_mount"] = "/volume",
        }),
    };

    private static X509Certificate2 Certificate(DateTimeOffset from, DateTimeOffset to)
    {
        using var key = ECDsa.Create();
        return new CertificateRequest("CN=runner", key, HashAlgorithmName.SHA256).CreateSelfSigned(from, to);
    }

    private RecoverySources Sources(string? endpoint = null, Func<string, JsonObject>? host = null, string? keyFile = null)
    {
        var volume = Directory.CreateDirectory(Path.Combine(root, "volume")).FullName;
        SecretKeys.Open(volume);
        var certificate = Certificate(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
        return new RecoverySources
        {
            Service = "runner", Product = "dbdatakit-runner", Version = "1.2.3", InstanceId = "runner-1",
            DataFolder = Path.Combine(root, "data"), Volume = volume, SettingsFile = Path.Combine(root, "data", "runner.yaml"), Listen = ["https://0.0.0.0:7840"],
            Environment = name => name == SecretKeyOptions.KeyFileVariable ? keyFile : null,
            Certificates = [new RecoveryCertificate("its certificate", Path.Combine(volume, "tls.pfx"), () => certificate)],
            State = new StateSettings("postgres", "Host=db;Database=dbdatakit;Username=dbdatakit_runner;Password=secret:dbdatakit:server:state:host")
            {
                Housekeeping = StateHousekeepingSettings.Defaults with { BackupDirectory = "backups", BackupKeep = 5 },
            },
            StateFrom = "the variables DBDATAKIT_STATE_RUNNER_*",
            Modules = ["runs", "audit"],
            Configuration = () => [new RecoveryConfig(RecoveryConfigKinds.GatewaysList, "the Gateways it tells", ["/volume/gateways.json"])],
            HostEndpoint = endpoint,
            AskHost = host,
        };
    }

    [Fact]
    public async Task A_report_names_the_folders_keys_configuration_and_state()
    {
        var report = await RecoveryReports.BuildAsync(Sources(), ct: Cancel);

        Assert.Equal(["data folder", "volume", "settings file", "listen", "state section", "host service"], report.Bootstrap.Select(i => i.Name));
        Assert.Contains("secret:dbdatakit:server:state:host", report.Bootstrap.Single(i => i.Name == "state section").Value, StringComparison.Ordinal);
        var ring = report.Keys.Single(k => k.Kind == RecoveryKeys.ServiceKeyRing);
        Assert.Equal(Path.Combine(root, "volume", "secrets", "keys"), ring.Where);
        Assert.NotNull(ring.Rotated);
        Assert.False(ring.Covered);   // outside the host nothing records a backup of it
        var certificate = report.Keys.Single(k => k.Kind == RecoveryKeys.ServiceCertificate);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), certificate.Expires);
        Assert.Equal("secret:dbdatakit:server:state:host", report.Keys.Single(k => k.Kind == RecoveryKeys.StateLoginPassword).Where);
        Assert.Equal([RecoveryConfigKinds.SettingsFile, RecoveryConfigKinds.StateVariables, RecoveryConfigKinds.GatewaysList], report.Configuration.Select(c => c.Kind));
        Assert.Equal(Path.Combine(root, "data", "backups"), report.State!.BackupDirectory);
        Assert.Equal(24, report.State.BackupEveryHours);
        Assert.Equal(5, report.State.BackupKeep);
        Assert.Null(report.Host);
    }

    [Fact]
    public async Task Under_the_host_each_path_is_also_named_where_it_is_on_the_machine()
    {
        var report = (await RecoveryReports.BuildAsync(Sources("unix:/run/dbdatakit/host.sock", _ => Host), ct: Cancel)).ToJson();

        Assert.Equal("srv-1", report["host"]!["machine"]!["name"]!.GetValue<string>());
        var gateways = report["configuration"]!.AsArray().Single(c => c!["kind"]!.GetValue<string>() == RecoveryConfigKinds.GatewaysList)!;
        Assert.Equal("volume dbdatakit-runner: gateways.json", gateways["paths"]![0]!["machine_path"]!.GetValue<string>());
        Assert.Null(report["keys"]!.AsArray().Single(k => k!["kind"]!.GetValue<string>() == RecoveryKeys.ServiceKeyRing)!["covered"]);
        Assert.Equal("/etc/dbdatakit/runner/runner.yaml", RecoveryReport.OnMachine("/data/runner.yaml", (JsonObject)Host["services"]![0]!));
        Assert.Equal("volume dbdatakit-runner", RecoveryReport.OnMachine("/volume", (JsonObject)Host["services"]![0]!));
        Assert.Null(RecoveryReport.OnMachine("/etc/other", (JsonObject)Host["services"]![0]!));
    }

    [Fact]
    public async Task A_host_that_does_not_answer_is_named_and_the_rest_of_the_report_still_comes()
    {
        var report = await RecoveryReports.BuildAsync(Sources("unix:/run/none.sock", _ => throw new IOException("no such socket")), ct: Cancel);

        Assert.Null(report.Host);
        Assert.Equal("The host service did not report the machine: no such socket", report.HostProblem);
        Assert.NotEmpty(report.Keys);
    }

    [Fact]
    public async Task A_key_the_platform_gives_is_named_by_its_file_and_not_read()
    {
        var report = await RecoveryReports.BuildAsync(Sources(keyFile: "/run/secrets/runner-key"), ct: Cancel);

        var key = report.Keys.Single(k => k.Kind == RecoveryKeys.ServiceKeyRing);
        Assert.Equal("/run/secrets/runner-key", key.Where);
        Assert.Equal("a key file the platform gives", key.Protection);
    }
}
