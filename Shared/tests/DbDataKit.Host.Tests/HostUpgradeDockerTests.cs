using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Hosting.Startup;
using DbDataKit.Sandbox;
using DbDataKit.Secrets.Store;
using Microsoft.Data.SqlClient;
using EngineNames = DbDataKit.Dialect.EngineNames;
using PostgresDefaults = DbDataKit.Dialect.PostgresDefaults;

namespace DbDataKit.Host.Tests;

/// <summary>
/// An upgrade by image and its rollback on Docker: the host runs the Runner from one image, upgrades it to a newer image that migrates its state at
/// its first start, then rolls back, and the old image starts on the restored state. The Runner is a stand-in built here from the database engine's
/// own image, which has its client: a shell script that waits for its login's password in its store, makes its table at version 1, refuses state
/// newer than its own version, and, in the newer image, migrates the table to version 2. On PostgreSQL the state database is the host's own state
/// container, where the host makes the Runner's login itself; on SQL Server it is the external server <c>DBDATAKIT_TEST_SQLSERVER</c> names, where
/// the test makes the login as an administrator would, and the way back is a database snapshot. The tests skip where no Docker engine answers (and
/// fail there with <c>DBDATAKIT_TEST_REQUIRE_DOCKER=true</c>), and the SQL Server one without that server.
/// </summary>
public sealed class HostUpgradeDockerTests : IClassFixture<HostUpgradeDockerTests.Engine>, IAsyncLifetime
{
    /// <summary>The PostgreSQL image of the state container and of the stand-in on PostgreSQL.</summary>
    private const string PostgresImage = "postgres:17";

    /// <summary>The SQL Server image of the stand-in on SQL Server, the one testenv runs unless DBDATAKIT_TEST_MSSQL_IMAGE names another.</summary>
    private const string MsSqlImage = "mcr.microsoft.com/mssql/server:2025-latest@sha256:245f6b1c8903edae52cb20fa31419cefcde1a49938bb8c3447099011fc871ca3";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly Engine engine;
    private readonly string root = Directory.CreateTempSubdirectory("host-upgrade-docker-").FullName;
    private readonly string prefix = "dbdatakit-test-" + Guid.NewGuid().ToString("N")[..8];
    private readonly List<string> images = [];

    public HostUpgradeDockerTests(Engine engine) => this.engine = engine;

    public ValueTask InitializeAsync()
    {
        // the folder of the host folders must be closed to other accounts' writes, as /etc/dbdatakit is; elsewhere than on Linux there are no
        // Unix modes to set, and each test skips at engine.Need()
        if (!OperatingSystem.IsLinux()) return ValueTask.CompletedTask;
        File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead
            | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (engine.Docker is { } docker)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            foreach (var id in await docker.ListAsync($"{ServiceContainerSpec.HostLabel}={prefix}", timeout.Token)) await docker.RemoveAsync(id, timeout.Token);
            foreach (var name in new[] { "runner", "state-runner" }) await docker.RemoveNetworkAsync($"{prefix}-{name}", timeout.Token);
            foreach (var name in new[] { "runner", "state" }) await docker.RemoveVolumeAsync($"{prefix}-{name}", timeout.Token);
            foreach (var image in images) await Engine.RemoveImageAsync(image);
        }
        try { Directory.Delete(root, recursive: true); } catch (UnauthorizedAccessException) { } catch (IOException) { }
    }

    [Fact(Timeout = HostTestTimeouts.Docker)]
    public async Task On_PostgreSQL_an_upgrade_keeps_a_copy_of_the_state_and_a_rollback_starts_the_old_image_on_it()
    {
        engine.Need();
        var docker = engine.Docker!;
        await engine.EnsureImageAsync(PostgresImage, Cancel);
        var postgres = (await docker.InspectImageAsync(PostgresImage, Cancel))!["Id"]!.GetValue<string>();
        var login = HostStateServer.LoginOf("runner");
        string Query(string sql) => $"psql -X -q -tA -v ON_ERROR_STOP=1 -h state -U {login} -d dbdatakit -c \"{sql}\"";
        var connect = $"umask 077; printf '*:*:*:{login}:%s\\n' \"$(cat /volume/secret)\" > /tmp/pgpass; export PGPASSFILE=/tmp/pgpass";
        var v1 = await StandInAsync(postgres, 1, login, connect, Query, Cancel);
        var v2 = await StandInAsync(postgres, 2, login, connect, Query, Cancel);
        var path = WriteSettings(v1, $"state:\n  engine: postgres\n  image: {postgres}\n");
        var platform = new DockerServiceContainers(docker);
        var state = $"{prefix}-state";
        async Task<string> Version() => (await docker.ExecAsync(state, ["psql", "-X", "-tA", "-U", PostgresDefaults.Superuser, "-d", "dbdatakit", "-c",
            $"SELECT v || ' ' || (SELECT count(*) FROM pg_tables WHERE tablename = 'migrated') FROM {login}_test.version"], Cancel)).Stdout.Trim();

        await UpgradeAndRollBackAsync(platform, path, v1, v2, admin: null, Version, beforeStart: null);
    }

    [Fact(Timeout = HostTestTimeouts.Docker)]
    public async Task On_PostgreSQL_an_upgrade_moves_the_state_container_to_the_release_s_image_of_its_major_version_and_leaves_it_for_another_major_version()
    {
        engine.Need();
        var docker = engine.Docker!;
        await engine.EnsureImageAsync(PostgresImage, Cancel);
        var postgres = (await docker.InspectImageAsync(PostgresImage, Cancel))!["Id"]!.GetValue<string>();
        // the release's PostgreSQL image: another image of PostgreSQL 17, and one that says it is PostgreSQL 18 (never started)
        var newer = await engine.CommitAsync(PostgresImage, "true", new JsonObject
        {
            ["User"] = "",
            ["Entrypoint"] = new JsonArray("docker-entrypoint.sh"),
            ["Cmd"] = new JsonArray("postgres"),
            ["Labels"] = new JsonObject { ["dbdatakit.test.mark"] = $"state-{Guid.NewGuid():N}" },
        }, Cancel);
        images.Add(newer);
        var nextMajor = await engine.CommitAsync(PostgresImage, "true", new JsonObject
        {
            ["User"] = "",
            ["Env"] = new JsonArray($"{HostStateServer.MajorVariable}=18"),
            ["Entrypoint"] = new JsonArray("docker-entrypoint.sh"),
            ["Cmd"] = new JsonArray("postgres"),
            ["Labels"] = new JsonObject { ["dbdatakit.test.mark"] = $"state-{Guid.NewGuid():N}" },
        }, Cancel);
        images.Add(nextMajor);
        Assert.NotEqual(postgres, newer);
        var login = HostStateServer.LoginOf("runner");
        string Query(string sql) => $"psql -X -q -tA -v ON_ERROR_STOP=1 -h state -U {login} -d dbdatakit -c \"{sql}\"";
        var connect = $"umask 077; printf '*:*:*:{login}:%s\\n' \"$(cat /volume/secret)\" > /tmp/pgpass; export PGPASSFILE=/tmp/pgpass";
        var v1 = await StandInAsync(postgres, 1, login, connect, Query, Cancel);
        var v2 = await StandInAsync(postgres, 2, login, connect, Query, Cancel);
        var path = WriteSettings(v1, $"state:\n  engine: postgres\n  image: {postgres}\n");
        var platform = new DockerServiceContainers(docker);
        var state = $"{prefix}-state";
        var container = $"{prefix}-runner";
        async Task<string> Version() => (await docker.ExecAsync(state, ["psql", "-X", "-tA", "-U", PostgresDefaults.Superuser, "-d", "dbdatakit", "-c",
            $"SELECT v || ' ' || (SELECT count(*) FROM pg_tables WHERE tablename = 'migrated') FROM {login}_test.version"], Cancel)).Stdout.Trim();
        async Task<string> StateImage() => (await docker.InspectAsync(state, Cancel))["Image"]!.GetValue<string>();
        // the images built here, as the release's attestation would name them (HostUpgradeTests check a release's attestation)
        ReleaseImages Release(string stateImage) => new("2026.12.20.0900", TestSigstore.Commit, new Dictionary<string, string> { ["runner"] = v2 }, v1, stateImage,
            "ghcr.io/example/dbdatakit-egress@sha256:" + new string('7', 64))
        {
            Attested = new HashSet<string>([v1, v2, stateImage], StringComparer.Ordinal),
        };

        await ReadyAsync(container, await StartAsync(platform, path, null));
        Assert.Equal("1 0", await Version());
        Assert.Equal(postgres, await StateImage());

        // the same major version: the way back is kept on the old image, then the state container runs the release's image on the same volume
        var moved = await new HostUpgrade(Settings(path), path, platform).UpgradeAsync(Release(newer), null, Cancel);

        Assert.Equal([("runner", v1, v2), (HostStateServer.Service, postgres, newer)], moved.Changes);
        Assert.Null(moved.StateKept);
        Assert.Equal(newer, Settings(path).State!.Image);
        Assert.Equal(newer, await StateImage());
        Assert.True((await docker.InspectAsync(state, Cancel))["State"]!["Running"]!.GetValue<bool>(), "the state container does not run on the release's image");
        Assert.Equal("1 0", await Version());
        var record = new HostUpgrade(Settings(path), path, platform).Pending()!;
        Assert.Equal((postgres, newer), (record.BeforeState, record.AfterState));
        await ReadyAsync(container, await StartAsync(platform, path, null));
        Assert.Equal("2 1", await Version());

        // the rollback starts the state container on its old image again and puts the state back in it
        await new HostUpgrade(Settings(path), path, platform).RollbackAsync(null, Cancel);

        Assert.Equal(postgres, Settings(path).State!.Image);
        Assert.Equal(postgres, await StateImage());
        await ReadyAsync(container, await StartAsync(platform, path, null));
        Assert.Equal("1 0", await Version());

        // another major version: the services move, the state container stays on its image, and the upgrade says why
        var kept = await new HostUpgrade(Settings(path), path, platform).UpgradeAsync(Release(nextMajor), null, Cancel);

        Assert.Equal([("runner", v1, v2)], kept.Changes);
        Assert.Equal($"The state container stays on {postgres}, PostgreSQL 17: the release's state image {nextMajor} is PostgreSQL 18, which does not read the data files of PostgreSQL 17. Moving the state database to it is a step of its own: a dump of the database and a restore into a container of the new image.", kept.StateKept);
        Assert.Equal(postgres, Settings(path).State!.Image);
        Assert.Equal(postgres, await StateImage());
        Assert.Equal((postgres, postgres), (new HostUpgrade(Settings(path), path, platform).Pending()!.BeforeState, new HostUpgrade(Settings(path), path, platform).Pending()!.AfterState));
        await ReadyAsync(container, await StartAsync(platform, path, null));
        Assert.Equal("2 1", await Version());
    }

    [Fact(Timeout = HostTestTimeouts.Docker)]
    public async Task The_console_asks_the_host_for_a_release_which_the_host_upgrades_to_with_its_watch_stopped_and_then_for_its_rollback()
    {
        engine.Need();
        var docker = engine.Docker!;
        await engine.EnsureImageAsync(PostgresImage, Cancel);
        var postgres = (await docker.InspectImageAsync(PostgresImage, Cancel))!["Id"]!.GetValue<string>();
        var login = HostStateServer.LoginOf("runner");
        string Query(string sql) => $"psql -X -q -tA -v ON_ERROR_STOP=1 -h state -U {login} -d dbdatakit -c \"{sql}\"";
        var connect = $"umask 077; printf '*:*:*:{login}:%s\\n' \"$(cat /volume/secret)\" > /tmp/pgpass; export PGPASSFILE=/tmp/pgpass";
        var v1 = await StandInAsync(postgres, 1, login, connect, Query, Cancel);
        var v2 = await StandInAsync(postgres, 2, login, connect, Query, Cancel);
        var path = WriteSettings(v1, $"state:\n  engine: postgres\n  image: {postgres}\n");
        var platform = new DockerServiceContainers(docker);
        var state = $"{prefix}-state";
        async Task<string> Version() => (await docker.ExecAsync(state, ["psql", "-X", "-tA", "-U", PostgresDefaults.Superuser, "-d", "dbdatakit", "-c",
            $"SELECT v || ' ' || (SELECT count(*) FROM pg_tables WHERE tablename = 'migrated') FROM {login}_test.version"], Cancel)).Stdout.Trim();
        // the release: the Runner on the new image, the runtime and the state container's image unchanged. Images built here have no digest a release
        // could name, so the release is given as fetched, with the images its attestation names; the fetch and its checks against the attestation and
        // SHA256SUMS are HostUpgradesTests'
        const string release = "2026.12.20.900";
        var fetched = new ReleaseImages(release, TestSigstore.Commit, new Dictionary<string, string> { ["runner"] = v2 }, v1, postgres,
            "ghcr.io/example/dbdatakit-egress@sha256:" + new string('7', 64))
        {
            Attested = new HashSet<string>([v1, v2], StringComparer.Ordinal),
        };

        var container = $"{prefix}-runner";
        await ReadyAsync(container, await StartAsync(platform, path, null));
        Assert.Equal("1 0", await Version());

        // the host as serve runs it: the console's endpoint and the Gateway's, and the upgrades handed to its loop
        var upgrades = new HostUpgrades(Settings(path), path, platform)
        {
            Stopping = Cancel,
            Fetch = (_, version, _) => version == release ? Task.FromResult(fetched) : throw new HostSettingsException($"no release {version}"),
        };
        var api = new HostApi(_ => new byte[32]) { Upgrades = upgrades, Stopping = Cancel };
        var console = HostApiSocket.Serve(api, "console", Path.Combine(root, "c.sock"), Cancel);
        var gateway = HostApiSocket.Serve(api, "gateway", Path.Combine(root, "g.sock"), Cancel);
        async Task ServeLoopAsync()
        {
            var watch = upgrades.WatchToken(Cancel);
            await Task.Delay(Timeout.Infinite, watch).ContinueWith(_ => { }, TaskScheduler.Default);
            Assert.True(await upgrades.RunWaitingAsync(Cancel), "the host handed serve no work");
            await upgrades.Settled;
            upgrades.Settings = Settings(path);
        }

        Assert.Contains("only the console's may", Assert.Throws<InvalidOperationException>(() => HostApiProtocol.AskUpgrade(gateway, "release", release, TimeSpan.FromSeconds(10))).Message);
        var accepted = HostApiProtocol.AskUpgrade(console, "release", release, TimeSpan.FromSeconds(10));
        Assert.Equal(v2, accepted["changes"]![0]!["to"]!.GetValue<string>());
        await ServeLoopAsync();

        var status = HostApiProtocol.GetUpgrade(console, TimeSpan.FromSeconds(10))!;
        Assert.True(status["last"]!["problem"] is null, status["last"]!["problem"]?.GetValue<string>());
        Assert.Equal(release, status["wayBack"]!["release"]!.GetValue<string>());
        Assert.Equal(v2, Settings(path).Services.Single().Image);
        Assert.False((await docker.InspectAsync(container, Cancel))["State"]!["Running"]!.GetValue<bool>(), "the upgrade left the runner running");
        await ReadyAsync(container, await StartAsync(platform, path, null));
        Assert.Equal("2 1", await Version());

        HostApiProtocol.AskUpgrade(console, "rollback", null, TimeSpan.FromSeconds(10));
        await ServeLoopAsync();
        Assert.True(HostApiProtocol.GetUpgrade(console, TimeSpan.FromSeconds(10))!["last"]!["problem"] is null);
        Assert.Equal(v1, Settings(path).Services.Single().Image);
        await ReadyAsync(container, await StartAsync(platform, path, null));
        Assert.Equal("1 0", await Version());
    }

    [Fact(Timeout = HostTestTimeouts.Docker)]
    public async Task On_SQL_Server_an_upgrade_keeps_a_snapshot_of_the_state_and_a_rollback_starts_the_old_image_on_it()
    {
        engine.Need();
        var server = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_SQLSERVER");
        if (string.IsNullOrEmpty(server)) Assert.Skip("DBDATAKIT_TEST_SQLSERVER names no SQL Server");
        var docker = engine.Docker!;
        var mssqlImage = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_MSSQL_IMAGE") is { Length: > 0 } named ? named : MsSqlImage;
        await engine.EnsureImageAsync(mssqlImage, Cancel);
        var adminBuilder = new SqlConnectionStringBuilder(server) { Pooling = false };
        // the service containers reach the test's SQL Server at this machine's address, as they would reach an external server
        var port = adminBuilder.DataSource.Split(',') is [_, var p] ? p : "1433";
        var address = MachineAddress();
        var database = "dbdatakit_upgrade_" + Guid.NewGuid().ToString("N")[..8];
        var login = database + "_runner";
        var password = "Login-" + Guid.NewGuid().ToString("N") + "-Aa1";
        await MsSql(adminBuilder.ConnectionString, $"CREATE DATABASE [{database}]");
        await MsSql(adminBuilder.ConnectionString, $"CREATE LOGIN [{login}] WITH PASSWORD = N'{password}', CHECK_POLICY = OFF");
        await MsSql(new SqlConnectionStringBuilder(adminBuilder.ConnectionString) { InitialCatalog = database }.ConnectionString,
            $"CREATE USER [{login}] FOR LOGIN [{login}]; GRANT CREATE SCHEMA, CREATE TABLE TO [{login}]");
        try
        {
            // the stand-in's sqlcmd takes its password from SQLCMDPASSWORD, set in the stand-in's own shell from its store
            string Query(string sql) => $"/opt/mssql-tools18/bin/sqlcmd -C -b -h -1 -W -S {address},{port} -U {login} -d {database} -Q \"SET NOCOUNT ON; {sql}\"";
            var connect = "export SQLCMDPASSWORD=\"$(cat /volume/secret)\"";
            var v1 = await StandInAsync(mssqlImage, 1, login, connect, Query, Cancel, mssql: true);
            var v2 = await StandInAsync(mssqlImage, 2, login, connect, Query, Cancel, mssql: true);
            var path = WriteSettings(v1, $"state:\n  engine: {EngineNames.SqlServer}\n  connection: \"Server={address},{port};Database={database};TrustServerCertificate=true\"\n");
            var platform = new DockerServiceContainers(docker);
            var inDatabase = new SqlConnectionStringBuilder(adminBuilder.ConnectionString) { InitialCatalog = database }.ConnectionString;
            async Task<string> Version() => await MsScalar(inDatabase,
                $"SELECT CAST(v AS varchar(9)) + ' ' + CAST((SELECT count(*) FROM sys.tables WHERE name = 'migrated') AS varchar(9)) FROM [{login}_test].version");
            // the administrator gives the login's password to the Runner's store once, as `dbdatakit state password runner` does
            async Task GivePassword(string container) =>
                Assert.True((await HostStateServer.StorePasswordAsync(platform, container, new HostedService(SuiteServices.Runner, v1, []), password, Cancel)).Ok);

            await UpgradeAndRollBackAsync(platform, path, v1, v2, new HostAdminLogin(adminBuilder.UserID, adminBuilder.Password), Version, GivePassword);
        }
        finally
        {
            foreach (var name in new[] { database + "_before_upgrade", database })
                await MsSql(adminBuilder.ConnectionString, $"IF DB_ID('{name}') IS NOT NULL BEGIN ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]; END");
            await MsSql(adminBuilder.ConnectionString, $"IF SUSER_ID('{login}') IS NOT NULL DROP LOGIN [{login}]");
        }
    }

    // the whole round: start on v1, upgrade to v2 (which migrates the state), roll back, and v1 starts on the state as it was before the upgrade
    private async Task UpgradeAndRollBackAsync(DockerServiceContainers platform, string path, string v1, string v2, HostAdminLogin? admin,
        Func<Task<string>> version, Func<string, Task>? beforeStart)
    {
        var docker = engine.Docker!;
        var container = $"{prefix}-runner";
        var first = await StartAsync(platform, path, beforeStart);
        await ReadyAsync(container, first);
        Assert.Equal("1 0", await version());

        // the upgrade changes the services' images and the runtime image; the state container (on PostgreSQL) keeps its image, which the release names
        var release = new ReleaseImages("2026.12.20.0900", TestSigstore.Commit, new Dictionary<string, string> { ["runner"] = v2 }, Settings(path).Runtime!,
            Settings(path).State!.Image ?? "docker.io/library/postgres@sha256:" + new string('6', 64), "ghcr.io/example/dbdatakit-egress@sha256:" + new string('7', 64))
        {
            // the images built here, as the release's attestation would name them (HostUpgradeTests check a release's attestation)
            Attested = new HashSet<string>([v2, Settings(path).Runtime!], StringComparer.Ordinal),
        };
        var result = await new HostUpgrade(Settings(path), path, platform).UpgradeAsync(release, admin, Cancel);

        Assert.Equal([("runner", v1, v2)], result.Changes);
        Assert.Null(result.StateKept);
        Assert.Equal(v2, Settings(path).Services.Single().Image);
        Assert.False((await docker.InspectAsync(container, Cancel))["State"]!["Running"]!.GetValue<bool>(), "the upgrade left the runner running");
        var record = new HostUpgrade(Settings(path), path, platform).Pending();
        Assert.NotNull(record);
        Assert.Equal(v1, record.Before["runner"]);

        // the host's next start makes the runner's container from the new image, whose first start migrates the state
        var second = await StartAsync(platform, path, beforeStart);
        await ReadyAsync(container, second);
        Assert.Equal("2 1", await version());
        Assert.True(File.Exists(Path.Combine(root, "runner", "started-v2")));

        var back = await new HostUpgrade(Settings(path), path, platform).RollbackAsync(admin, Cancel);

        Assert.Equal("2026.12.20.0900", back.Release);
        Assert.Equal(v1, Settings(path).Services.Single().Image);
        Assert.Null(new HostUpgrade(Settings(path), path, platform).Pending());
        Assert.False(Directory.Exists(Path.Combine(root, "rollback")));
        // the old image starts on the restored state: it would refuse the state of version 2 and never answer its health check
        var third = await StartAsync(platform, path, beforeStart);
        await ReadyAsync(container, third);
        Assert.Equal("1 0", await version());
        Assert.False(File.Exists(Path.Combine(root, "runner", "started-v2")), "the runner's host folder was not put back");
        Assert.True(File.Exists(Path.Combine(root, "runner", "started-v1")));
    }

    private HostSettings Settings(string path) => HostSettingsFile.Load(path) with { Prefix = prefix, WatchSeconds = 1 };

    private async Task<string> StartAsync(DockerServiceContainers platform, string path, Func<string, Task>? beforeStart)
    {
        var status = Assert.Single(await new ServiceHost(Settings(path), platform).StartAsync(Cancel));
        Assert.True(status.Problem is null, status.Problem);
        if (beforeStart is not null) await beforeStart(status.Container!);
        return status.Container!;
    }

    // the host's settings file with the Runner on its image, the runtime of sandboxed runs (never started here) and the state section given
    private string WriteSettings(string runner, string state)
    {
        var path = Path.Combine(root, "host.yaml");
        File.WriteAllText(path, $"schema: host/1\nfolders: {root}\nwatch_seconds: 1\nruntime: {runner}\nservices:\n  runner:\n    image: {runner}\n    publish: []\n{state}");
        return path;
    }

    // waits until the stand-in has opened its state and written its mark, failing with what it wrote when its container stops first
    private async Task ReadyAsync(string name, string id)
    {
        var docker = engine.Docker!;
        var until = DateTime.UtcNow.AddSeconds(120);
        while (true)
        {
            var inspected = await docker.InspectAsync(id, Cancel);
            if (inspected["State"]!["Running"]!.GetValue<bool>() && (await docker.ExecAsync(id, ["test", "-f", "/volume/ready"], Cancel)).ExitCode == 0) return;
            if (!inspected["State"]!["Running"]!.GetValue<bool>() || DateTime.UtcNow > until)
            {
                var (stdout, stderr, _) = await docker.LogsAsync(id, 65536, Cancel);
                Assert.Fail($"The stand-in in {name} did not open its state (running: {inspected["State"]!["Running"]}, exit code {inspected["State"]!["ExitCode"]}): {stdout} {stderr}");
            }
            await Task.Delay(500, Cancel);
        }
    }

    /// <summary>
    /// A stand-in Runner image of <paramref name="version"/>, on the engine's own image, that keeps its table in the schema <c>&lt;login&gt;_test</c>: its program <c>dbdatakit-runner</c> answers the host's
    /// <c>secret list</c>, <c>secret set</c> and <c>secret delete</c> of its state password and of the mark of a change of it with files in its volume, and its process opens the state with <paramref name="query"/>.
    /// </summary>
    private async Task<string> StandInAsync(string baseImage, int version, string login, string connect, Func<string, string> query, CancellationToken cancel, bool mssql = false)
    {
        var user = TestAccount.User(root);
        var table = login + "_test";
        var make = mssql
            ? $"IF SCHEMA_ID('{table}') IS NULL EXEC('CREATE SCHEMA [{table}]'); IF OBJECT_ID('{table}.version') IS NULL BEGIN CREATE TABLE [{table}].version (v int NOT NULL); INSERT INTO [{table}].version VALUES (1); END"
            : $"CREATE SCHEMA IF NOT EXISTS {table}; CREATE TABLE IF NOT EXISTS {table}.version (v int NOT NULL); INSERT INTO {table}.version SELECT 1 WHERE NOT EXISTS (SELECT 1 FROM {table}.version)";
        var migrate = mssql
            ? $"CREATE TABLE [{table}].migrated (note nvarchar(20)); UPDATE [{table}].version SET v = 2"
            : $"CREATE TABLE {table}.migrated (note text); UPDATE {table}.version SET v = 2";
        var service = $"""
            #!/bin/sh
            rm -f /volume/ready
            while [ ! -s /volume/secret ]; do sleep 0.2; done
            {connect}
            until {query("SELECT 1")} > /dev/null 2>&1; do sleep 0.5; done
            {query(make)} || exit 2
            have=$({query($"SELECT v FROM {(mssql ? $"[{table}]" : table)}.version")}) || exit 2
            if [ "$have" -gt {version} ]; then echo "the state is at version $have, newer than this image's {version}"; exit 3; fi
            if [ {version} -ge 2 ] && [ "$have" -lt 2 ]; then {query(migrate)} || exit 2; fi
            date >> /data/started-v{version}
            touch /volume/ready
            trap 'exit 0' TERM
            while :; do sleep 1; done
            """;
        const string secrets = """
            #!/bin/sh
            case "$1 $2 $3" in
              "secret list "*) [ -s /volume/secret ] && echo dbdatakit:server:state:host; [ -e /volume/changing ] && echo dbdatakit:server:state:host-changing; exit 0 ;;
              "secret set dbdatakit:server:state:host") umask 077; tr -d '\n' > /volume/secret; exit 0 ;;
              "secret set dbdatakit:server:state:host-changing") cat > /dev/null; touch /volume/changing; exit 0 ;;
              "secret delete dbdatakit:server:state:host-changing") rm -f /volume/changing; exit 0 ;;
            esac
            exit 2
            """;
        string B64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n") + "\n"));
        var (uid, gid) = (user.Split(':')[0], user.Split(':')[1]);
        var id = await engine.CommitAsync(baseImage,
            $"install -d -o {uid} -g {gid} -m 0700 /data /volume && echo {B64(service)} | base64 -d > /usr/local/bin/standin && " +
            $"echo {B64(secrets)} | base64 -d > /usr/local/bin/dbdatakit-runner && chmod 0755 /usr/local/bin/standin /usr/local/bin/dbdatakit-runner",
            new JsonObject
            {
                ["User"] = user,
                ["Entrypoint"] = new JsonArray(),
                ["Cmd"] = new JsonArray("/usr/local/bin/standin"),
                ["Healthcheck"] = new JsonObject { ["Test"] = new JsonArray("CMD-SHELL", "test -f /volume/ready"), ["Interval"] = 1_000_000_000L, ["Retries"] = 3 },
                ["Labels"] = new JsonObject { ["dbdatakit.test.mark"] = $"v{version}-{Guid.NewGuid():N}" },
            }, cancel);
        images.Add(id);
        return id;
    }

    // this machine's address on its first network that is not a container platform's, where a container reaches a port the machine publishes
    private static string MachineAddress() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                && !n.Name.StartsWith("docker", StringComparison.Ordinal) && !n.Name.StartsWith("br-", StringComparison.Ordinal) && !n.Name.StartsWith("veth", StringComparison.Ordinal))
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .First(a => a.AddressFamily == AddressFamily.InterNetwork)
            .ToString();

    private static async Task MsSql(string connection, string statement)
    {
        await using var db = new SqlConnection(connection);
        await db.OpenAsync(Cancel);
        await using var command = new SqlCommand(statement, db);
        await command.ExecuteNonQueryAsync(Cancel);
    }

    private static async Task<string> MsScalar(string connection, string query)
    {
        await using var db = new SqlConnection(new SqlConnectionStringBuilder(connection) { Pooling = false }.ConnectionString);
        await db.OpenAsync(Cancel);
        await using var command = new SqlCommand(query, db);
        return Convert.ToString(await command.ExecuteScalarAsync(Cancel), System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }

    /// <summary>The Docker engine on this machine, or why there is none.</summary>
    public sealed class Engine : IAsyncLifetime
    {
        private string? missing;

        internal DockerApi? Docker { get; private set; }

        public void Need()
        {
            if (missing is null) return;
            Assert.False(string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_TEST_REQUIRE_DOCKER"), "true", StringComparison.OrdinalIgnoreCase),
                "Docker is required but " + missing);
            Assert.Skip(missing);
        }

        public async ValueTask InitializeAsync()
        {
            if (!OperatingSystem.IsLinux()) { missing = "the host service runs on Linux"; return; }
            if (!File.Exists(DockerApi.DockerSocket)) { missing = $"no Docker engine socket at {DockerApi.DockerSocket}"; return; }
            Docker = new DockerApi(DockerApi.DockerSocket);
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                if (!await Docker.PingAsync(timeout.Token)) missing = $"the Docker engine at {DockerApi.DockerSocket} did not answer";
            }
            catch (Exception e) when (e is HttpRequestException or SocketException or OperationCanceledException or ContainerPlatformUnavailableException)
            {
                missing = $"the Docker engine at {DockerApi.DockerSocket} did not answer: {e}";
            }
        }

        public async Task EnsureImageAsync(string image, CancellationToken cancel)
        {
            if (!await Docker!.ImageExistsAsync(image, cancel)) await Docker.PullAsync(image, cancel);
        }

        /// <summary>An image of <paramref name="baseImage"/> after <paramref name="setup"/> ran in it as root, with <paramref name="config"/> as its settings.</summary>
        public async Task<string> CommitAsync(string baseImage, string setup, JsonObject config, CancellationToken cancel)
        {
            var maker = await Docker!.CreateAsync(new JsonObject
            {
                ["Image"] = baseImage,
                ["User"] = "0",
                ["Entrypoint"] = new JsonArray("sh", "-c"),
                ["Cmd"] = new JsonArray(setup),
                ["Labels"] = new JsonObject { [ServiceContainerSpec.HostLabel] = "test-image" },
            }, cancel);
            try
            {
                await Docker.StartAsync(maker, cancel);
                if (await Docker.WaitAsync(maker, cancel) is var made and not 0)
                {
                    var (stdout, stderr, _) = await Docker.LogsAsync(maker, 65536, cancel);
                    Assert.Fail($"Making the stand-in image exited with {made}: {stdout} {stderr}");
                }
                using var http = Http();
                using var response = await http.PostAsJsonAsync($"commit?container={maker}", config, cancel);
                var body = await response.Content.ReadAsStringAsync(cancel);
                Assert.True(response.IsSuccessStatusCode, $"commit failed: {body}");
                return JsonNode.Parse(body)!["Id"]!.GetValue<string>();
            }
            finally
            {
                await Docker.RemoveAsync(maker, CancellationToken.None);
            }
        }

        public static async Task RemoveImageAsync(string image)
        {
            using var http = Http();
            using (await http.DeleteAsync($"images/{image}?force=true")) { }
        }

        // POST /commit and DELETE /images, which DockerApi has no calls for, since only tests make images
        private static HttpClient Http() => new(new SocketsHttpHandler
        {
            ConnectCallback = async (_, token) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(DockerApi.DockerSocket), token);
                return new NetworkStream(socket, ownsSocket: true);
            },
        }) { BaseAddress = new Uri("http://docker/v1.44/") };

        public ValueTask DisposeAsync()
        {
            Docker?.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
