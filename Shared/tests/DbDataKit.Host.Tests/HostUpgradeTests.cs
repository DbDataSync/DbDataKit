using System.Security.Cryptography;
using DbDataKit.Hosting.Startup;
using Microsoft.Data.SqlClient;
using Npgsql;

namespace DbDataKit.Host.Tests;

/// <summary>
/// The upgrade's checks of a release, its rewrite of the settings file and the way back of the state database on each engine, without containers.
/// The way back's tests run against the suite's test engines (<c>DBDATAKIT_TEST_POSTGRES</c>, <c>DBDATAKIT_TEST_SQLSERVER</c>) and skip without them.
/// </summary>
public sealed class HostUpgradeTests : IDisposable
{
    private const string Old = "ghcr.io/example/dbdatakit-runner@sha256:1111111111111111111111111111111111111111111111111111111111111111";
    private const string New = "ghcr.io/example/dbdatakit-runner@sha256:2222222222222222222222222222222222222222222222222222222222222222";
    private const string Runtime = "ghcr.io/example/dbdatakit-runtime@sha256:3333333333333333333333333333333333333333333333333333333333333333";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly string root = Directory.CreateTempSubdirectory("host-upgrade-").FullName;
    private readonly TestSigstore sigstore = new();

    public void Dispose()
    {
        sigstore.Dispose();
        Directory.Delete(root, recursive: true);
    }

    private static readonly string HostImage = "ghcr.io/example/dbdatakit-host@sha256:" + new string('9', 64);

    // a release's images.json, its SHA256SUMS listing the hash given (the file's own unless another is named), and the attestation of both and every image
    private string Release(string runner, string? listedHash = null, bool sums = true)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "release-" + Guid.NewGuid().ToString("N")[..6])).FullName;
        var path = Path.Combine(folder, "images.json");
        var images = string.Join(",\n", SuiteServices.All.Select(s => HostedService.NameOf(s)).Select(n =>
            $"    \"{n}\": \"{(n == "runner" ? runner : $"ghcr.io/example/dbdatakit-{n}@sha256:{new string('4', 64)}")}\""));
        File.WriteAllText(path, $"{{\n  \"schema\": \"dbdatakit-release-images/3\",\n  \"version\": \"2026.12.20.0900\",\n  \"commit\": \"{TestSigstore.Commit}\",\n  \"images\": {{\n{images},\n    \"runtime\": \"{Runtime}\",\n    \"egress\": \"ghcr.io/example/dbdatakit-egress@sha256:{new string('7', 64)}\",\n    \"state\": \"docker.io/library/postgres@sha256:{new string('6', 64)}\",\n    \"host\": \"{HostImage}\"\n  }}\n}}\n");
        var hash = listedHash ?? Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
        if (sums) File.WriteAllText(Path.Combine(folder, "SHA256SUMS"), $"{new string('5', 64)}  dbdatakit-v2026.12.20.0900-linux-x64.zip\n{hash}  images.json\n");
        var release = HostInstall.ReadImages(path);
        sigstore.SignInto(folder, [.. TestSigstore.Files([.. new[] { path, Path.Combine(folder, "SHA256SUMS") }.Where(File.Exists)]),
            .. TestSigstore.Images([.. release.Images.Values, release.Runtime, release.State, release.Egress, release.Host!])]);
        return path;
    }

    [Fact]
    public void A_release_zip_and_its_files_check_only_when_the_attestation_names_each_and_SHA256SUMS_lists_each_hash()
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "zip")).FullName;
        var zip = Path.Combine(folder, "dbdatakit-v2026.12.20.0900-linux-x64.zip");
        File.WriteAllText(zip, "the host's program");
        var sums = Path.Combine(folder, "SHA256SUMS");
        File.WriteAllText(sums, $"{Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(zip)))}  {Path.GetFileName(zip)}\n");
        var bundle = sigstore.SignInto(folder, TestSigstore.Files(zip, sums));

        Assert.Equal(TestSigstore.Commit, HostRelease.CheckFiles(zip, [sums, bundle], sigstore.Trust).Commit);
        Assert.Contains("release.sigstore.json is not among its files", Assert.Throws<HostSettingsException>(() => HostRelease.CheckFiles(zip, [sums], sigstore.Trust)).Message);
        Assert.Contains("SHA256SUMS is not among its files", Assert.Throws<HostSettingsException>(() => HostRelease.CheckFiles(zip, [bundle], sigstore.Trust)).Message);
        // a release signed by another Sigstore than the program trusts
        using var other = new TestSigstore();
        Assert.Throws<HostSettingsException>(() => HostRelease.CheckFiles(zip, [sums, bundle], other.Trust));

        // a zip changed after the release was signed
        File.WriteAllText(zip, "another program");
        var changed = Assert.Throws<HostSettingsException>(() => HostRelease.CheckFiles(zip, [sums, bundle], sigstore.Trust));
        Assert.Contains("which the release's attestation", changed.Message);
        Assert.EndsWith("Nothing was installed.", changed.Message);
    }

    [Fact]
    public void The_release_s_image_list_is_read_only_when_its_SHA256SUMS_lists_its_hash()
    {
        var release = HostRelease.Read(Release(New), sigstore.Trust);
        Assert.Equal("2026.12.20.0900", release.Version);
        Assert.Equal(New, release.Images["runner"]);

        var forged = Release(New, listedHash: new string('6', 64));
        var refused = Assert.Throws<HostSettingsException>(() => HostRelease.Read(forged, sigstore.Trust));
        Assert.Contains($"and the release's SHA256SUMS lists {new string('6', 64)}: the file is not the release's. The host upgrades nothing.", refused.Message);

        var alone = Release(New, sums: false);
        Assert.Contains("the release's SHA256SUMS is not beside it", Assert.Throws<HostSettingsException>(() => HostRelease.Read(alone, sigstore.Trust)).Message);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task An_image_the_platform_holds_under_another_digest_than_the_release_names_is_refused()
    {
        var platform = new Images();
        // every image here is one the release's attestation names; what is checked is what the platform holds
        IReadOnlySet<string> attested = new[] { '1', '2', '7', 'd' }.Select(c => "sha256:" + new string(c, 64)).ToHashSet();
        platform.Held[New] = new ServiceImage("sha256:" + new string('a', 64), "10103:10103") { RepoDigests = [New] };
        Assert.Null(await HostRelease.CheckImageAsync(platform, New, attested, Cancel));

        // Docker Hub's short names and the engine's long ones are the same image
        var hub = "postgres@sha256:" + new string('7', 64);
        platform.Held[hub] = new ServiceImage("sha256:" + new string('b', 64), "999") { RepoDigests = ["docker.io/library/postgres@sha256:" + new string('7', 64)] };
        Assert.Null(await HostRelease.CheckImageAsync(platform, hub, attested, Cancel));

        platform.Held[Old] = new ServiceImage("sha256:" + new string('c', 64), "10103:10103") { RepoDigests = [New] };
        Assert.Contains($"whose digests are {New}, not sha256:1111", await HostRelease.CheckImageAsync(platform, Old, attested, Cancel));

        // an image built on this machine is named by its id, and must have it
        var id = "sha256:" + new string('d', 64);
        platform.Held[id] = new ServiceImage("sha256:" + new string('e', 64), "10103:10103");
        Assert.Contains("which is not that image", await HostRelease.CheckImageAsync(platform, id, attested, Cancel));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_release_whose_image_does_not_match_its_digest_upgrades_nothing()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var path = Path.Combine(root, "host.yaml");
        var text = $"schema: host/1\nfolders: {root}\nruntime: {Runtime}\nservices:\n  runner:\n    image: {Old}\nstate:\n  engine: postgres\n  image: postgres@sha256:{new string('8', 64)}\n";
        File.WriteAllText(path, text);
        var platform = new Images();
        // the platform holds the release's runner under another digest: a registry that served other content than the release names
        platform.Held[New] = new ServiceImage("sha256:" + new string('a', 64), "10103:10103") { RepoDigests = ["ghcr.io/example/dbdatakit-runner@sha256:" + new string('9', 64)] };
        platform.Held[Runtime] = new ServiceImage("sha256:" + new string('f', 64), "65534:65534") { RepoDigests = [Runtime] };
        var upgrade = new HostUpgrade(HostSettingsFile.Load(path), path, platform);

        var refused = await Assert.ThrowsAsync<HostUpgradeException>(() => upgrade.UpgradeAsync(HostRelease.Read(Release(New), sigstore.Trust), null, Cancel));

        Assert.StartsWith("The images of release 2026.12.20.0900 do not match what it names, so the host upgrades nothing:", refused.Message);
        Assert.Equal(text, File.ReadAllText(path));
        Assert.Empty(platform.Stopped);
        Assert.Null(upgrade.Pending());
    }

    [Fact]
    public void Only_the_image_lines_of_the_services_and_the_runtime_line_change_in_the_settings_file()
    {
        var text = "# my settings\nschema: host/1\nfolders: /etc/dbdatakit   # where the folders are\nservices:\n  console:\n    image: " + Old.Replace("runner", "console") +
            "\n    publish: [7800]\n  runner:\n    image: \"" + Old + "\"   # pinned\nstate:\n  engine: postgres\n  image: postgres@sha256:" + new string('8', 64) + "\n";

        var upgraded = HostSettingsText.WithImages(text, new Dictionary<string, string> { ["runner"] = New, ["gateway"] = "unused" }, Runtime);

        Assert.Equal("# my settings\nschema: host/1\nruntime: " + Runtime + "\nfolders: /etc/dbdatakit   # where the folders are\nservices:\n  console:\n    image: " +
            Old.Replace("runner", "console") + "\n    publish: [7800]\n  runner:\n    image: " + New + "   # pinned\nstate:\n  engine: postgres\n  image: postgres@sha256:" +
            new string('8', 64) + "\n", upgraded);
        // the way back writes the old ones, and a runtime the settings had none of goes away
        Assert.Equal(text.Replace("\"" + Old + "\"", Old), HostSettingsText.WithImages(upgraded, new Dictionary<string, string> { ["runner"] = Old }, null));
    }

    [Fact]
    public void The_state_section_s_image_line_changes_only_when_the_state_container_moves()
    {
        var before = "postgres@sha256:" + new string('8', 64);
        var after = "ghcr.io/example/dbdatakit-state@sha256:" + new string('6', 64);
        var text = "schema: host/1\nservices:\n  runner:\n    image: " + Old + "\nstate:\n  engine: postgres\n  image: " + before + "   # PostgreSQL 17\n";
        var images = new Dictionary<string, string> { ["runner"] = New };

        Assert.Equal(text.Replace(Old, New, StringComparison.Ordinal), HostSettingsText.WithImages(text, images, null));
        Assert.Equal(text.Replace(Old, New, StringComparison.Ordinal).Replace(before, after, StringComparison.Ordinal), HostSettingsText.WithImages(text, images, null, state: after));
        // a service's image line is never taken for the state's
        Assert.Contains("    image: " + New + "\n", HostSettingsText.WithImages(text, images, null, state: after));
    }

    [Fact]
    public void The_egress_line_changes_only_where_the_settings_file_has_one()
    {
        var egress = "ghcr.io/example/dbdatakit-egress@sha256:" + new string('7', 64);
        var newer = "ghcr.io/example/dbdatakit-egress@sha256:" + new string('5', 64);
        var text = "schema: host/1\nnetwork: gateway\negress: " + egress + "   # the sidecar\nservices:\n  runner:\n    image: " + Old + "\n";

        Assert.Equal(text.Replace(egress, newer), HostSettingsText.WithImages(text, new Dictionary<string, string>(), null, newer));
        // no egress image given: the line stays as it is
        Assert.Equal(text, HostSettingsText.WithImages(text, new Dictionary<string, string>(), null));
        // a file without the line gets none
        var without = "schema: host/1\nservices:\n  runner:\n    image: " + Old + "\n";
        Assert.Equal(without, HostSettingsText.WithImages(without, new Dictionary<string, string>(), null, newer));
    }

    [Fact]
    public void An_upgrade_or_a_rollback_does_not_run_while_the_host_service_holds_its_lock()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        using (HostLock.Acquire(root))
        {
            var refused = Assert.Throws<HostUpgradeException>(() => HostLock.Acquire(root));
            Assert.Contains("The host service runs", refused.Message);
        }
        using (HostLock.Acquire(root)) { }
    }

    [Fact]
    public void A_host_folder_is_copied_and_put_back_with_its_files_modes_and_links()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var folder = Directory.CreateDirectory(Path.Combine(root, "runner", "config")).Parent!.FullName;
        File.WriteAllText(Path.Combine(folder, "server.yaml"), "before");
        File.SetUnixFileMode(Path.Combine(folder, "server.yaml"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.WriteAllText(Path.Combine(folder, "config", "a.txt"), "a");
        File.CreateSymbolicLink(Path.Combine(folder, "current"), "config/a.txt");
        var copy = Path.Combine(root, "rollback", "folders", "runner");

        HostFolderCopy.Copy(folder, copy);
        File.WriteAllText(Path.Combine(folder, "server.yaml"), "after");
        File.WriteAllText(Path.Combine(folder, "migrated"), "new");
        HostFolderCopy.Replace(copy, folder);

        Assert.Equal("before", File.ReadAllText(Path.Combine(folder, "server.yaml")));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(folder, "server.yaml")));
        Assert.False(File.Exists(Path.Combine(folder, "migrated")));
        Assert.Equal("config/a.txt", new FileInfo(Path.Combine(folder, "current")).LinkTarget);
        Assert.Equal("a", File.ReadAllText(Path.Combine(folder, "current")));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task On_PostgreSQL_the_way_back_is_a_copy_of_the_database_and_a_rollback_puts_it_back_with_its_owner_and_rights()
    {
        var admin = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_POSTGRES");
        if (string.IsNullOrEmpty(admin)) Assert.Skip("DBDATAKIT_TEST_POSTGRES names no PostgreSQL server");
        var builder = new NpgsqlConnectionStringBuilder(admin);
        var database = "dbdatakit_upgrade_" + Guid.NewGuid().ToString("N")[..8];
        var login = database + "_login";
        await Sql(admin, $"CREATE ROLE {login} LOGIN", $"CREATE DATABASE {database}", $"GRANT CREATE ON DATABASE {database} TO {login}");
        try
        {
            var inDatabase = new NpgsqlConnectionStringBuilder(admin) { Database = database, Pooling = false }.ConnectionString;
            await Sql(inDatabase, "CREATE TABLE version (v int)", "INSERT INTO version VALUES (1)");
            // the server and the database, as the host's settings name them: no login and no password
            var connection = $"Host={builder.Host};Port={builder.Port};Database={database}";
            var wayBack = new PostgresWayBack(new NpgsqlAdmin(connection, new HostAdminLogin(builder.Username!, builder.Password!)), database);

            await wayBack.TakeAsync(Cancel);
            await Sql(inDatabase, "UPDATE version SET v = 2", "CREATE TABLE migrated (note text)");
            await wayBack.RestoreAsync(Cancel);

            Assert.Equal("1", await Scalar(inDatabase, "SELECT v FROM version"));
            Assert.Equal("0", await Scalar(inDatabase, "SELECT count(*) FROM pg_tables WHERE tablename = 'migrated'"));
            // the login may still make its schemas in the database, and the copy is gone
            Assert.Equal("True", await Scalar(admin, $"SELECT has_database_privilege('{login}', '{database}', 'CREATE')"));
            Assert.Equal("0", await Scalar(admin, $"SELECT count(*) FROM pg_database WHERE datname LIKE '{database}_%'"));

            await wayBack.TakeAsync(Cancel);
            await wayBack.DropAsync(Cancel);
            Assert.Equal("0", await Scalar(admin, $"SELECT count(*) FROM pg_database WHERE datname LIKE '{database}_%'"));
        }
        finally
        {
            foreach (var name in new[] { database, database + "_before_upgrade", database + "_after_upgrade" })
                await Sql(admin, $"DROP DATABASE IF EXISTS {name} WITH (FORCE)");
            await Sql(admin, $"DROP ROLE IF EXISTS {login}");
        }
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task On_PostgreSQL_a_rollback_that_waits_for_a_lock_another_session_holds_fails_naming_the_statement()
    {
        var admin = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_POSTGRES");
        if (string.IsNullOrEmpty(admin)) Assert.Skip("DBDATAKIT_TEST_POSTGRES names no PostgreSQL server");
        var builder = new NpgsqlConnectionStringBuilder(admin);
        var database = "dbdatakit_upgrade_" + Guid.NewGuid().ToString("N")[..8];
        await Sql(admin, $"CREATE DATABASE {database}");
        try
        {
            var connection = $"Host={builder.Host};Port={builder.Port};Database={database}";
            var wayBack = new PostgresWayBack(new NpgsqlAdmin(connection, new HostAdminLogin(builder.Username!, builder.Password!), lockWait: TimeSpan.FromSeconds(2)), database);
            await wayBack.TakeAsync(Cancel);

            // another session, on the server's own database, holds a lock on the state database's entry until it ends its transaction
            await using var holder = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(admin) { Pooling = false }.ConnectionString);
            await holder.OpenAsync(Cancel);
            await using var held = await holder.BeginTransactionAsync(Cancel);
            await using (var comment = new NpgsqlCommand($"COMMENT ON DATABASE {database} IS 'held by the test'", holder, held))
                await comment.ExecuteNonQueryAsync(Cancel);

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var refused = await Assert.ThrowsAsync<HostUpgradeException>(() => wayBack.RestoreAsync(Cancel));
            Assert.Contains($"ALTER DATABASE \"{database}\" RENAME TO", refused.Message);
            Assert.Contains("waited more than 2 seconds for a lock", refused.Message);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"the rollback waited {watch.Elapsed.TotalSeconds:0} seconds");
            await held.RollbackAsync(Cancel);
        }
        finally
        {
            foreach (var name in new[] { database, database + "_before_upgrade", database + "_after_upgrade" })
                await Sql(admin, $"DROP DATABASE IF EXISTS {name} WITH (FORCE)");
        }
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task On_SQL_Server_each_statement_of_the_way_back_has_the_way_back_s_limits()
    {
        var admin = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_SQLSERVER");
        if (string.IsNullOrEmpty(admin)) Assert.Skip("DBDATAKIT_TEST_SQLSERVER names no SQL Server");
        var builder = new SqlConnectionStringBuilder(admin);
        var wayBack = new SqlServerWayBack($"Server={builder.DataSource};Database=master;TrustServerCertificate=true", new HostAdminLogin(builder.UserID, builder.Password));

        await using var db = await wayBack.OpenAsync(Cancel);
        await using var command = SqlServerWayBack.Command(db, "SELECT @@LOCK_TIMEOUT");
        Assert.Equal((int)StateWayBackLimits.LockWait.TotalMilliseconds, (int)(await command.ExecuteScalarAsync(Cancel))!);
        Assert.Equal((int)StateWayBackLimits.Statement.TotalSeconds, command.CommandTimeout);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task On_SQL_Server_the_way_back_is_a_database_snapshot_and_a_rollback_reverts_to_it()
    {
        var admin = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_SQLSERVER");
        if (string.IsNullOrEmpty(admin)) Assert.Skip("DBDATAKIT_TEST_SQLSERVER names no SQL Server");
        var builder = new SqlConnectionStringBuilder(admin) { Pooling = false };
        var database = "dbdatakit_upgrade_" + Guid.NewGuid().ToString("N")[..8];
        await MsSql(builder.ConnectionString, $"CREATE DATABASE [{database}]");
        try
        {
            var inDatabase = new SqlConnectionStringBuilder(builder.ConnectionString) { InitialCatalog = database }.ConnectionString;
            await MsSql(inDatabase, "CREATE TABLE version (v int); INSERT INTO version VALUES (1)");
            var connection = $"Server={builder.DataSource};Database={database};TrustServerCertificate=true";
            var wayBack = new SqlServerWayBack(connection, new HostAdminLogin(builder.UserID, builder.Password));

            await wayBack.TakeAsync(Cancel);
            Assert.Equal(1, await MsScalar(builder.ConnectionString, $"SELECT count(*) FROM sys.databases WHERE name = '{database}_before_upgrade' AND source_database_id = DB_ID('{database}')"));
            await MsSql(inDatabase, "UPDATE version SET v = 2; CREATE TABLE migrated (note nvarchar(10))");
            await wayBack.RestoreAsync(Cancel);

            Assert.Equal(1, await MsScalar(inDatabase, "SELECT v FROM version"));
            Assert.Equal(0, await MsScalar(inDatabase, "SELECT count(*) FROM sys.tables WHERE name = 'migrated'"));
            Assert.Equal(0, await MsScalar(builder.ConnectionString, $"SELECT count(*) FROM sys.databases WHERE name = '{database}_before_upgrade'"));
            Assert.Equal(0, await MsScalar(builder.ConnectionString, $"SELECT count(*) FROM sys.databases WHERE name = '{database}' AND user_access <> 0"));

            // a database of the way back's name that is not its snapshot is never dropped
            await MsSql(builder.ConnectionString, $"CREATE DATABASE [{database}_before_upgrade]");
            var taken = await Assert.ThrowsAsync<HostUpgradeException>(() => wayBack.TakeAsync(Cancel));
            Assert.Contains("that is not a snapshot of", taken.Message);
        }
        finally
        {
            foreach (var name in new[] { database + "_before_upgrade", database })
                await MsSql(builder.ConnectionString, $"IF DB_ID('{name}') IS NOT NULL DROP DATABASE [{name}]");
        }
    }

    private static async Task Sql(string connection, params string[] statements)
    {
        await using var db = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connection) { Pooling = false }.ConnectionString);
        await db.OpenAsync(Cancel);
        foreach (var statement in statements)
        {
            await using var command = new NpgsqlCommand(statement, db);
            await command.ExecuteNonQueryAsync(Cancel);
        }
    }

    private static async Task<string?> Scalar(string connection, string query)
    {
        await using var db = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connection) { Pooling = false }.ConnectionString);
        await db.OpenAsync(Cancel);
        await using var command = new NpgsqlCommand(query, db);
        return Convert.ToString(await command.ExecuteScalarAsync(Cancel), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task MsSql(string connection, string statement)
    {
        await using var db = new SqlConnection(connection);
        await db.OpenAsync(Cancel);
        await using var command = new SqlCommand(statement, db);
        await command.ExecuteNonQueryAsync(Cancel);
    }

    private static async Task<int> MsScalar(string connection, string query)
    {
        await using var db = new SqlConnection(new SqlConnectionStringBuilder(connection) { Pooling = false }.ConnectionString);
        await db.OpenAsync(Cancel);
        await using var command = new SqlCommand(query, db);
        return Convert.ToInt32(await command.ExecuteScalarAsync(Cancel), System.Globalization.CultureInfo.InvariantCulture);
    }

    // a platform that holds the images it is given and records what is pulled and stopped; nothing else is asked of it before the release is refused
    internal sealed class Images : IServiceContainers
    {
        public Dictionary<string, ServiceImage> Held { get; } = [];
        public List<string> Pulled { get; } = [];
        public List<string> Stopped { get; } = [];

        public string Name => "fake";

        public Task<ServiceImage?> ImageAsync(string image, CancellationToken cancel) => Task.FromResult(Held.GetValueOrDefault(image));

        public Task PullAsync(string image, CancellationToken cancel)
        {
            Pulled.Add(image);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<ServiceContainer>> ListAsync(string host, CancellationToken cancel) => Task.FromResult<IReadOnlyList<ServiceContainer>>([]);

        public Task<ServiceContainer?> FindAsync(string name, CancellationToken cancel) => Task.FromResult<ServiceContainer?>(null);

        public Task<string> CreateAsync(ServiceContainerSpec spec, CancellationToken cancel) => throw new InvalidOperationException("not expected");

        public Task StartAsync(string id, CancellationToken cancel) => throw new InvalidOperationException("not expected");

        public Task StopAsync(string id, int seconds, CancellationToken cancel)
        {
            Stopped.Add(id);
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string id, CancellationToken cancel) => throw new InvalidOperationException("not expected");

        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, CancellationToken cancel) =>
            throw new InvalidOperationException("not expected");

        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, ReadOnlyMemory<byte> input, CancellationToken cancel) =>
            throw new InvalidOperationException("not expected");

        public Task<string> CreateAsync(StateContainerSpec spec, CancellationToken cancel) => throw new InvalidOperationException("not expected");
    }
}
