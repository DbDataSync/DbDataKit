using DbDataKit.Host;
using DbDataKit.Host.Tests;
using EngineNames = DbDataKit.Dialect.EngineNames;
namespace DbDataHost.Tests;

/// <summary>
/// <c>dbdatakit</c>'s commands and their refusals. The tests that ask the Docker engine skip where none answers, and fail there with
/// <c>DBDATAKIT_TEST_REQUIRE_DOCKER=true</c>; the service containers themselves are tested in DbDataKit.Host.Tests.
/// </summary>
public sealed class HostProgramTests : IDisposable
{
    private const string Digest = "sha256:0a0e20d12b84b081fb737fddb92d8d205edce9ac2dc62796d2aab30f03804498";
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly string root = Directory.CreateTempSubdirectory("host-program-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private async Task<(int Code, string Output, string Error)> Run(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = await HostProgram.RunAsync(args, output, error, Cancel);
        return (code, output.ToString(), error.ToString());
    }

    private string Settings(string text)
    {
        var path = Path.Combine(root, "host.yaml");
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void Status_says_whether_the_sandboxed_runs_run_on_gvisor_and_where_they_do_not_why_and_where_to_read_how()
    {
        Assert.Equal("runs       sandboxed runs on gVisor (the runtime runsc)",
            HostProgram.RunsLine(HostRuns.RuntimeOf(new HashSet<string> { "runc", "runsc" }), "/var/run/docker.sock"));
        Assert.Equal("runs       sandboxed runs on runc, without gVisor: the container platform at /var/run/docker.sock has no runtime runsc (docs/host-service.md, \"gVisor\")",
            HostProgram.RunsLine(HostRuns.RuntimeOf(new HashSet<string> { "runc" }), "/var/run/docker.sock"));
    }

    [Fact]
    public async Task An_option_the_program_does_not_take_is_refused_with_its_usage()
    {
        var (code, _, error) = await Run("serve", "--platform", "/x");
        Assert.Equal(2, code);
        Assert.Contains("'--platform' is not an option of serve", error);

        (code, var output, _) = await Run("--help");
        Assert.Equal(0, code);
        Assert.Contains($"(default `host.yaml` in the settings folder of the host service (`dbdatakit`) on `{Environment.MachineName.ToLowerInvariant()}`)", output);
    }

    private const string Commit = "26d16513386ffaa790b1c32f927544f1322e4194";

    [Fact]
    public async Task Settings_trust_lists_a_commit_in_the_settings_once_and_keeps_every_other_line()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var path = Settings($"# mine\nschema: host/1\nruntime: {Digest}\nservices:\n  runner:\n    image: {Digest}\n");
        var (code, output, error) = await Run("settings", "trust", Commit.ToUpperInvariant(), "--settings", path);
        Assert.True(code == 0, error);
        Assert.Contains($"Added {Commit} to trusted_release_commits", output);
        var text = File.ReadAllText(path);
        Assert.StartsWith("# mine\nschema: host/1\n", text);
        Assert.Equal([Commit], HostSettingsFile.Load(path).TrustedReleaseCommits);

        // again, and a second commit into the list the file has
        (code, output, _) = await Run("settings", "trust", Commit, "--settings", path);
        Assert.Equal(0, code);
        Assert.Contains("lists the commit already", output);
        const string other = "0123456789abcdef0123456789abcdef01234567";
        (code, _, error) = await Run("settings", "trust", other, "--settings", path);
        Assert.True(code == 0, error);
        Assert.Equal([other, Commit], HostSettingsFile.Load(path).TrustedReleaseCommits.Order());
        Assert.Equal(1, File.ReadAllLines(path).Count(l => l.StartsWith("trusted_release_commits:", StringComparison.Ordinal)));

        (code, _, error) = await Run("settings", "trust", "abc", "--settings", path);
        Assert.Equal(1, code);
        Assert.Contains("is not a full commit id", error);
        (code, _, error) = await Run("settings", "trust", "--settings", path);
        Assert.Equal(2, code);
        Assert.Contains("needs at least one commit", error);
    }

    [Fact]
    public void The_commits_service_install_and_vm_create_are_told_to_trust_are_full_commit_ids_in_lower_case()
    {
        Assert.Equal([Commit], HostProgram.TrustedCommits([Commit.ToUpperInvariant(), Commit]));
        var e = Assert.Throws<DbDataKit.VmKeeper.VmKeeperException>(() => HostProgram.TrustedCommits(["26d1651"]));
        Assert.Contains("--trust-release-commit is a full commit id (40 hex digits), not '26d1651'", e.Message);
    }

    [Fact]
    public void Service_install_takes_the_release_the_package_put_beside_the_program()
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "program")).FullName;
        foreach (var name in new[] { "dbdatakit-v2026.12.21.1000-linux-x64.zip", "SHA256SUMS", "release.sigstore.json", "images.json", "dbdatakit-v2026.12.21.1000-win-x64.zip" })
            File.WriteAllText(Path.Combine(folder, name), name);
        var single = new Dictionary<string, string>();
        var many = new Dictionary<string, List<string>>();
        HostProgram.UseReleaseBesideProgram(folder, single, many);
        Assert.Equal(Path.Combine(folder, "dbdatakit-v2026.12.21.1000-linux-x64.zip"), single["--release"]);
        Assert.Equal(["SHA256SUMS", "release.sigstore.json", "images.json"], many["--release-file"].Select(Path.GetFileName));

        // a release without images.json (a snapshot) goes in without it
        File.Delete(Path.Combine(folder, "images.json"));
        single.Clear();
        many.Clear();
        HostProgram.UseReleaseBesideProgram(folder, single, many);
        Assert.Equal(["SHA256SUMS", "release.sigstore.json"], many["--release-file"].Select(Path.GetFileName));
    }

    [Fact]
    public void Service_install_takes_gvisors_archive_the_package_downloaded_beside_the_program_unless_one_is_named()
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "program")).FullName;
        var single = new Dictionary<string, string> { ["--release"] = "other.zip" };
        HostProgram.UseReleaseBesideProgram(folder, single, []);
        Assert.False(single.ContainsKey("--gvisor"));
        Assert.Null(HostProgram.GvisorBesideProgram(folder));

        // the archive takes the name of gVisor's own address, as Scoop saves it
        var archive = Path.Combine(folder, DbDataKit.VmKeeper.GvisorPin.Current.ArchiveName);
        Assert.Equal("gvisor.tar.bz2", Path.GetFileName(archive));
        File.WriteAllText(archive, "archive");
        HostProgram.UseReleaseBesideProgram(folder, single, []);
        Assert.Equal(archive, single["--gvisor"]);
        Assert.Equal(archive, HostProgram.GvisorBesideProgram(folder));

        single["--gvisor"] = "mine.tar.bz2";
        HostProgram.UseReleaseBesideProgram(folder, single, []);
        Assert.Equal("mine.tar.bz2", single["--gvisor"]);
    }

    [Fact]
    public void Service_install_uses_the_release_and_the_files_its_options_name_as_given()
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "program")).FullName;
        File.WriteAllText(Path.Combine(folder, "dbdatakit-v2026.12.21.1000-linux-x64.zip"), "zip");
        var single = new Dictionary<string, string> { ["--release"] = "other.zip" };
        var many = new Dictionary<string, List<string>>();
        HostProgram.UseReleaseBesideProgram(folder, single, many);
        Assert.Equal("other.zip", single["--release"]);
        Assert.Empty(many);

        // files named without a release go with the release beside the program as they are
        single.Clear();
        many["--release-file"] = ["mine.json"];
        HostProgram.UseReleaseBesideProgram(folder, single, many);
        Assert.Equal(["mine.json"], many["--release-file"]);
    }

    [Fact]
    public void Service_install_refuses_to_pick_among_several_releases_beside_the_program()
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "program")).FullName;
        File.WriteAllText(Path.Combine(folder, "dbdatakit-v2026.12.21.1000-linux-x64.zip"), "a");
        File.WriteAllText(Path.Combine(folder, "dbdatakit-v2026.12.22.1000-linux-x64.zip"), "b");
        var single = new Dictionary<string, string>();
        var e = Assert.Throws<DbDataKit.VmKeeper.VmKeeperException>(() => HostProgram.UseReleaseBesideProgram(folder, single, []));
        Assert.Contains("2 release zips", e.Message);
        Assert.Contains("name the one to install with --release", e.Message);

        // a folder with no release leaves the options as they are, so the install says what it needs
        HostProgram.UseReleaseBesideProgram(Path.Combine(root, "nothing"), single, []);
        Assert.Empty(single);
    }

    [Fact]
    public async Task A_command_that_is_not_the_host_s_own_is_asked_of_the_console_of_the_machine_the_settings_describe()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var missing = Path.Combine(root, "none.yaml");
        var (code, _, error) = await Run("user", "list", "--settings", missing);
        Assert.Equal(1, code);
        Assert.StartsWith($"dbdatakit: 'user' is not a command of the host service, and the host asks the console for it with the settings in `{missing}`: ", error);

        // a machine whose settings name no console has none to ask; the platform is asked nothing before that
        var path = Settings($"schema: host/1\nplatform: {Path.Combine(root, "docker.sock")}\nservices:\n  runner:\n    image: {Digest}\n");
        (code, _, error) = await Run("user", "list", "--settings", path);
        Assert.Equal(1, code);
        Assert.StartsWith("No container platform answers on", error);

        (code, _, error) = await Run("--settings", path);
        Assert.Equal(2, code);
        Assert.StartsWith("dbdatakit: name a command.", error);
    }

    /// <summary>
    /// `dbdatakit signer ...` runs a command in the signer's container on the console's machine: the root's export needs a new file and a passphrase
    /// typed or piped, never an argument, and the commands need the container platform.
    /// </summary>
    [Fact]
    public async Task The_signer_s_commands_take_a_file_and_a_passphrase_from_standard_input_and_need_the_platform()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var path = Settings($"schema: host/1\nplatform: {Path.Combine(root, "docker.sock")}\nservices:\n  console:\n    image: {Digest}\n");

        var (code, _, error) = await Run("signer");
        Assert.Equal(2, code);
        Assert.StartsWith("Usage: dbdatakit signer export-root", error);
        (code, _, error) = await Run("signer", "export-root", "--settings", path);
        Assert.Equal(2, code);
        Assert.Contains("signer export-root takes the export file", error);
        (code, _, error) = await Run("signer", "status", "hunter2", "--settings", path);
        Assert.Equal(2, code);
        Assert.Contains("'hunter2' is not an option of signer status", error);

        var existing = Path.Combine(root, "root.sealed");
        File.WriteAllText(existing, "kept");
        (code, _, error) = await Run("signer", "export-root", existing, "--settings", path);
        Assert.Equal(1, code);
        Assert.Contains("is there already; the root is exported once, to a new file", error);
        var none = new StringWriter();
        code = await HostProgram.RunAsync(["signer", "export-root", Path.Combine(root, "new.sealed"), "--settings", path], new StringWriter(), none, Cancel, input: new StringReader(""));
        Assert.Equal(2, code);
        Assert.Contains("the passphrase is the first line of standard input, and none came", none.ToString());

        var unreached = new StringWriter();
        code = await HostProgram.RunAsync(["signer", "export-root", Path.Combine(root, "new.sealed"), "--settings", path], new StringWriter(), unreached, Cancel, input: new StringReader("a long passphrase\n"));
        Assert.Equal(1, code);
        Assert.StartsWith("No container platform answers on", unreached.ToString());
        Assert.False(File.Exists(Path.Combine(root, "new.sealed")));

        // a restore takes a copy the host kept, opened here under the host's master key before the signer is asked
        (code, _, error) = await Run("signer", "restore", "--settings", path);
        Assert.Equal(2, code);
        Assert.Contains("signer restore takes a copy of the signer's records", error);
        var records = Path.Combine(root, "signer-records.json");
        File.WriteAllText(records, """{"schema": "signer-records/1"}""");
        (code, _, error) = await Run("signer", "restore", records, "--settings", path);
        Assert.Equal(1, code);
        Assert.Contains($"the copy cannot be restored: {records} is of the schema signer-records/1, not a copy of the signer's records", error);
    }

    [Fact]
    public async Task Vault_reset_asks_the_host_of_the_first_node_to_set_its_cluster_up_again_and_only_there()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        var path = Settings($"schema: host/1\nfolders: {root}\nservices:\n  runner:\n    image: {Digest}\n");
        var settings = HostSettingsFile.Load(path);
        var master = HostMasterKey.For(settings, path);
        master.Ensure();
        var secrets = new HostVaultSecrets(settings.KeyFolder, master);

        var (code, _, error) = await Run("vault", "--settings", path);
        Assert.Equal(2, code);
        Assert.StartsWith("Usage: dbdatakit vault reset", error);
        (code, _, error) = await Run("vault", "reset", "--settings", path);
        Assert.Equal(1, code);
        Assert.Contains("this host keeps no recovery key of an OpenBao cluster", error);

        // a set-up still going on initialises a new node itself
        secrets.StoreRecovery("work", System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        (code, var output, _) = await Run("vault", "reset", "--settings", path);
        Assert.Equal(0, code);
        Assert.Contains("nothing is to be reset", output);
        Assert.False(secrets.RecoveryRecord("work")!.Reset);

        // a finished set-up: the host sets the cluster up again once it finds its node not initialised; the recovery key and the cluster's id stay
        secrets.MarkRecovery("work", configured: true, reported: true);
        secrets.MarkCluster("work", "c808c508-ed91-89e5-64f5-1211abd91324");
        (code, output, _) = await Run("vault", "reset", "--settings", path);
        Assert.Equal(0, code);
        Assert.Contains("the host sets up the cluster of the zone 'work' again", output);
        Assert.Equal(new HostVaultRecovery("work", true, true, "c808c508-ed91-89e5-64f5-1211abd91324", true), secrets.RecoveryRecord("work"));
        Assert.NotNull(secrets.RecoveryKey("work"));
    }

    [Fact]
    public async Task Policy_import_keeps_a_group_s_part_signed_by_the_suite_the_machine_joined_and_refuses_any_other()
    {
        var now = DateTimeOffset.UtcNow;
        using var suite = DbDataKit.Trust.SuiteRoot.Create("console-1", now.AddDays(-1), DbDataKit.Trust.LocalSuiteIssuer.TestDomain);
        using var authority = suite.MakeAuthority(now.AddDays(-1));
        var path = Settings($"schema: host/1\nfolders: {root}\nservices:\n  runner:\n    image: {Digest}\n");
        var settings = HostSettingsFile.Load(path);
        string Part(string? part, long number, DbDataKit.Trust.SuiteAuthority? by = null) =>
            DbDataKit.Trust.PublishedPolicy.Sign(by ?? authority, number, now, DbDataKit.Trust.TrustPolicy.Empty, [], [], part: part);
        string Write(string name, string text)
        {
            var file = Path.Combine(root, name);
            File.WriteAllText(file, text);
            return file;
        }

        var (code, _, error) = await Run("policy", "import", "--settings", path);
        Assert.Equal(2, code);
        Assert.StartsWith("Usage: dbdatakit policy import", error);
        var eu = Write("eu-5.json", Part("runner/eu", 5));
        (code, _, error) = await Run("policy", "import", eu, "--settings", path);
        Assert.Equal(1, code);
        Assert.Contains("this machine has joined no console, so it holds no suite root", error);

        Directory.CreateDirectory(Path.Combine(settings.KeyFolder, "suite"));
        File.WriteAllText(Path.Combine(settings.KeyFolder, "suite", DbDataKit.Trust.SuiteTrustFolder.AuthorityFile), authority.Root.ExportCertificatePem());
        (code, var output, error) = await Run("policy", "import", eu, "--settings", path);
        Assert.True(code == 0, error);
        Assert.Contains("The part for runner/eu is imported: number 5", output);
        var imported = new HostImportedPolicies(settings);
        Assert.Equal(File.ReadAllText(eu), imported.Read("runner/eu"));
        Assert.Null(imported.Read("runner/us"));

        // an older part, the whole policy and a part of another suite are refused, naming the file, and change nothing
        (code, _, error) = await Run("policy", "import", Write("eu-4.json", Part("runner/eu", 4)), "--settings", path);
        Assert.Equal(1, code);
        Assert.Contains("older than number 5", error);
        (code, _, error) = await Run("policy", "import", Write("whole.json", Part(null, 6)), "--settings", path);
        Assert.Equal(1, code);
        Assert.Contains("is the whole policy, which only the console holds", error);
        using var otherSuite = DbDataKit.Trust.SuiteRoot.Create("console-2", now.AddDays(-1), DbDataKit.Trust.LocalSuiteIssuer.TestDomain);
        using var other = otherSuite.MakeAuthority(now.AddDays(-1));
        (code, _, error) = await Run("policy", "import", Write("other.json", Part("runner/eu", 9, other)), "--settings", path);
        Assert.Equal(1, code);
        Assert.Contains("other.json", error);
        Assert.Contains("not signed by this suite's root", error);
        Assert.Equal(File.ReadAllText(eu), imported.Read("runner/eu"));

        // the hosts' part is the host's own policy from then on; - reads it from standard input
        code = await HostProgram.RunAsync(["policy", "import", "-", "--settings", path], new StringWriter(), new StringWriter(), Cancel, input: new StringReader(Part("host", 7)));
        Assert.Equal(0, code);
        Assert.Equal("host", settings.SuiteTrust().Policy()!.For);
    }

    [Fact]
    public void Status_prints_each_link_the_host_recorded_with_when_it_last_worked_and_what_Monitoring_says_of_it()
    {
        var now = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        var file = Path.Combine(root, DbDataKit.Monitoring.LinkBook.FileName);
        var clock = new Clock { Now = now.AddHours(-3) };
        var book = new DbDataKit.Monitoring.LinkBook(clock, file);
        book.Succeeded("policy", "console (console.example.com)", now.AddDays(5), "secret reads, source reads and calls from peers stop");
        book.Succeeded("renewal", "console (console.example.com)", now.AddDays(20));
        clock.Now += TimeSpan.FromHours(1);
        book.Failed("renewal", "console (console.example.com)", DbDataKit.Monitoring.LinkFailure.Network, "connection refused");

        // the file outlives the host's process: status reads what the serving host recorded
        var lines = HostProgram.LinkLines(DbDataKit.Monitoring.LinkBook.ReadFile(file), now).ToList();
        Assert.Equal(
        [
            $"link       policy (console (console.example.com)): last worked at {now.AddHours(-3):u}, deadline {now.AddDays(5):u}",
            $"link       warning: renewal (console (console.example.com)): failing for 2 hours (last failure: network, connection refused); last worked at {now.AddHours(-3):u}; its deadline is at {now.AddDays(20):u}.",
        ], lines);
        Assert.Empty(HostProgram.LinkLines(DbDataKit.Monitoring.LinkBook.ReadFile(Path.Combine(root, "none.json")), now));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task State_grants_prints_each_service_s_login_on_an_external_server_and_state_password_reads_standard_input_only()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var path = Settings($"schema: host/1\nservices:\n  console:\n    image: {Digest}\n  runner:\n    image: {Digest}\nstate:\n  engine: postgres\n  connection: \"Host=db.example.com;Database=suite\"\n");

        var (code, output, _) = await Run("state", "grants", "--settings", path);
        Assert.Equal(0, code);
        Assert.Contains("CREATE ROLE dbdatakit_console LOGIN;", output);
        Assert.Contains("GRANT CREATE ON DATABASE suite TO dbdatakit_runner_main;", output);

        (code, output, _) = await Run("state", "grants", "runner", "--settings", path);
        Assert.DoesNotContain("dbdatakit_console", output);
        (code, _, var error) = await Run("state", "grants", "gateway", "--settings", path);
        Assert.Equal(1, code);
        Assert.Contains("does not run a service named 'gateway'; it runs console, runner", error);

        // the password is never an argument: a second word is refused, and with no line on standard input nothing is stored
        (code, _, error) = await Run("state", "password", "runner", "hunter2", "--settings", path);
        Assert.Equal(2, code);
        Assert.Contains("'hunter2' is not an option of state password", error);
        var none = new StringWriter();
        code = await HostProgram.RunAsync(["state", "password", "runner", "--settings", path], new StringWriter(), none, Cancel, input: new StringReader(""));
        Assert.Equal(2, code);
        Assert.Contains("the password is typed at the terminal or is the first line of standard input, and none came", none.ToString());

        // a state container the host starts needs neither command
        var container = Settings($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\nstate:\n  engine: postgres\n  image: postgres@{Digest}\n");
        (code, _, error) = await Run("state", "grants", "--settings", container);
        Assert.Equal(1, code);
        Assert.Contains("the host makes each service's login and stores its password itself", error);

        // a reset is for the state container the host starts, and names its service
        (code, _, error) = await Run("state", "reset", "--settings", container);
        Assert.Equal(2, code);
        Assert.Contains("state reset names the service", error);
        (code, _, error) = await Run("state", "reset", "gateway", "--settings", container);
        Assert.Equal(1, code);
        Assert.Contains("does not run a service named 'gateway'", error);
        // the settings file is written again with the external server
        Settings($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\nstate:\n  engine: postgres\n  connection: \"Host=db.example.com;Database=suite\"\n");
        (code, _, error) = await Run("state", "reset", "runner", "--settings", path);
        Assert.Equal(2, code);
        Assert.Contains("name an administrator's login there with --admin <login>", error);
        Assert.Contains("give it to the runner's store with `dbdatakit state password runner`", error);
    }

    [Fact]
    public async Task State_logins_takes_an_administrator_s_login_of_an_external_server_with_its_password_on_standard_input_only()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var path = Settings($"schema: host/1\nplatform: {Path.Combine(root, "docker.sock")}\nservices:\n  runner:\n    image: {Digest}\nstate:\n  engine: postgres\n  connection: \"Host=db.example.com;Database=suite\"\n");

        var (code, _, error) = await Run("state", "logins", "--settings", path);
        Assert.Equal(2, code);
        Assert.Contains("name it with --admin <login>, whose password the host asks for or reads when piped", error);
        (code, _, error) = await Run("state", "logins", "--admin", "dbadmin", "secret-in-an-argument", "--settings", path);
        Assert.Equal(1, code);
        Assert.Contains("does not run a service named 'secret-in-an-argument'", error);
        (code, _, error) = await Run("state", "password", "runner", "--admin", "dbadmin", "--settings", path);
        Assert.Equal(2, code);
        Assert.Contains("'--admin' is not an option of state password", error);

        // with no line on standard input nothing is asked of the server
        var none = new StringWriter();
        code = await HostProgram.RunAsync(["state", "logins", "--admin", "dbadmin", "--settings", path], new StringWriter(), none, Cancel, input: new StringReader(""));
        Assert.Equal(2, code);
        Assert.Contains("the password of dbadmin is typed at the terminal or is the first line of standard input, and none came", none.ToString());

        // with its password, the command needs the container platform the services' stores are reached through
        none = new StringWriter();
        code = await HostProgram.RunAsync(["state", "logins", "--admin", "dbadmin", "--settings", path], new StringWriter(), none, Cancel, input: new StringReader("hunter2\n"));
        Assert.Equal(1, code);
        Assert.Contains("no container platform answers on", none.ToString());
        Assert.DoesNotContain("hunter2", none.ToString());

        // a state container the host starts: the host makes the logins itself, and takes no administrator's login
        var container = Settings($"schema: host/1\nservices:\n  runner:\n    image: {Digest}\nstate:\n  engine: postgres\n  image: postgres@{Digest}\n");
        (code, _, error) = await Run("state", "logins", "--admin", "dbadmin", "--settings", container);
        Assert.Equal(1, code);
        Assert.Contains("the host makes each service's login and stores its password itself", error);
        (code, _, error) = await Run("state", "reset", "runner", "--admin", "dbadmin", "--settings", container);
        Assert.Equal(1, code);
        Assert.Contains("state reset takes no --admin there", error);
    }

    [Fact]
    public async Task Settings_the_host_does_not_take_stop_it_naming_the_file()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var missing = Path.Combine(root, "none.yaml");
        var (code, _, error) = await Run("check", "--settings", missing);
        Assert.Equal(1, code);
        // a file the person named outside the host's settings folder is named as they gave it
        Assert.Equal($"`{missing}`: the host service's settings file is not there.", error.Trim());

        var path = Settings("schema: host/1\nservices:\n  runner:\n    image: dbdatakit-runner:dev\n");
        (code, _, error) = await Run("serve", "--settings", path);
        Assert.Equal(1, code);
        Assert.Contains($"`{path}`: `services.runner.image` (line 4) is 'dbdatakit-runner:dev', which is not pinned", error);
    }

    [Fact]
    public async Task Check_fails_when_no_container_platform_answers_on_the_socket_the_settings_name()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var socket = Path.Combine(root, "docker.sock");
        var path = Settings($"schema: host/1\nplatform: {socket}\nservices:\n  runner:\n    image: {Digest}\n");

        var (code, _, error) = await Run("check", "--settings", path);

        Assert.Equal(1, code);
        Assert.StartsWith($"No container platform answers on {socket}: start Docker", error);
    }

    [Fact]
    public async Task Check_and_status_answer_on_the_machine_s_Docker_engine()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/var/run/docker.sock"))
        {
            Assert.False(string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_TEST_REQUIRE_DOCKER"), "true", StringComparison.OrdinalIgnoreCase),
                "Docker is required but no engine socket is at /var/run/docker.sock");
            Assert.Skip("no Docker engine socket at /var/run/docker.sock");
        }
        var path = Settings($"schema: host/1\nfolders: {root}\nservices:\n  workspace:\n    image: {Digest}\n");

        var (code, output, error) = await Run("check", "--settings", path);
        Assert.True(code == 0, error);
        Assert.Equal($"The settings in `{path}` are right, and the container platform answers on /var/run/docker.sock.", output.Trim());

        // no container of this machine's host is named dbdatakit-workspace here, or one is: either way status reads it and changes nothing
        (code, output, error) = await Run("status", "--settings", path);
        Assert.True(code == 0, error);
        // the release the services run comes first: this machine holds none that names the image
        Assert.StartsWith("release    none of the releases the host holds names every image the services run\nworkspace ", output.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task An_upgrade_to_a_release_that_is_not_attested_or_whose_image_list_does_not_match_is_refused_and_changes_nothing()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var path = Settings($"schema: host/1\nfolders: {root}\nservices:\n  runner:\n    image: {Digest}\n");
        var before = File.ReadAllText(path);
        var images = Images(runner: "ghcr.io/example/dbdatakit-runner@sha256:" + new string('b', 64));
        var sums = Path.Combine(root, "SHA256SUMS");
        using var sigstore = new TestSigstore();
        Task<(int Code, string Output, string Error)> Upgrade() => Run(sigstore.Trust, "upgrade", "--images", images, "--settings", path);
        void Sign() => sigstore.SignInto(root, TestSigstore.Files([.. new[] { images, sums }.Where(File.Exists)]));

        // a release with no attestation: nothing shows the release workflow made it
        var (code, _, error) = await Upgrade();
        Assert.Equal(1, code);
        Assert.Contains("the release's attestation release.sigstore.json is not beside it, so the host cannot tell that " +
            "https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml on refs/heads/main or refs/tags/dbdatakit/v* made the release", error);

        // an attestation of another workflow: the suite's own trust refuses it
        var fork = TestSigstore.Suite with { Repository = "someone/fork" };
        File.WriteAllText(Path.Combine(root, ReleaseTrust.BundleFile), sigstore.Sign(TestSigstore.Files(images), by: fork));
        (code, _, error) = await Upgrade();
        Assert.Equal(1, code);
        Assert.Contains("it was signed by https://github.com/someone/fork/.github/workflows/suite-release.yml@refs/heads/main, another repository or workflow", error);

        // attested, with no SHA256SUMS beside the release's image list
        Sign();
        (code, _, error) = await Upgrade();
        Assert.Equal(1, code);
        Assert.Contains("the release's SHA256SUMS is not beside it, so the host cannot check the file", error);

        // an attested SHA256SUMS that lists another hash: images.json is not the release's
        File.WriteAllText(sums, $"{new string('c', 64)}  images.json\n");
        Sign();
        (code, _, error) = await Upgrade();
        Assert.Equal(1, code);
        Assert.Contains($"and the release's SHA256SUMS lists {new string('c', 64)}: the file is not the release's. The host upgrades nothing.", error);

        // a byte of images.json changed after it was signed, and its SHA256SUMS written again to match: the attestation does not name it
        File.WriteAllText(sums, $"{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(images)))}  images.json\n");
        Sign();
        File.WriteAllText(images, File.ReadAllText(images).Replace("bbbb", "bbbc", StringComparison.Ordinal));
        File.WriteAllText(sums, $"{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(images)))}  images.json\n");
        (code, _, error) = await Upgrade();
        Assert.Equal(1, code);
        Assert.StartsWith($"{images} has the SHA-256 ", error);
        Assert.Contains("which the release's attestation", error);
        Assert.Equal(before, File.ReadAllText(path));

        // release check says the same of each file
        (code, var output, error) = await Run(sigstore.Trust, "release", "check", root);
        Assert.Equal(1, code);
        Assert.Contains("images.json", output);
        Assert.Contains("NOT ATTESTED", output);
        Assert.Contains("are not the ones https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml@refs/heads/main made", error);

        // upgrade is the host's own command, never asked of the console
        Assert.Contains("upgrade", DbDataKit.Host.ConsoleCommands.HostCommands);
        (code, _, error) = await Run("upgrade", "--settings", path);
        Assert.Equal(2, code);
        Assert.StartsWith("dbdatakit: upgrade needs --images", error);
        (code, _, error) = await Run("upgrade", "--images", images, "--settings", Path.Combine(root, "missing.yaml"));
        Assert.Equal(1, code);
        Assert.DoesNotContain("asks the console", error);
        (code, _, error) = await RunWith("", "upgrade", "rollback", "--admin", "sa", "--settings", path);
        Assert.Equal(2, code);
        Assert.Equal("dbdatakit: the password of sa is typed at the terminal or is the first line of standard input, and none came.", error.Trim());
    }

    [Fact]
    public async Task A_snapshot_of_a_branch_checks_only_on_a_machine_whose_settings_list_its_commit()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var images = Images();
        File.WriteAllText(Path.Combine(root, "SHA256SUMS"), $"{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(images)))}  images.json\n");
        using var sigstore = new TestSigstore();
        File.WriteAllText(Path.Combine(root, ReleaseTrust.BundleFile),
            sigstore.Sign([.. TestSigstore.Files(images, Path.Combine(root, "SHA256SUMS")), .. TestSigstore.Images([.. DbDataKit.Host.HostInstall.ReadImages(images).Images.Values,
                $"ghcr.io/example/dbdatakit-runtime@{Digest}", $"ghcr.io/example/dbdatakit-egress@{Digest}", $"docker.io/library/postgres@{Digest}", $"ghcr.io/example/dbdatakit-host@{Digest}"])], gitRef: "refs/heads/feature-x"));
        var plain = Settings($"schema: host/1\nfolders: {root}\nservices:\n  runner:\n    image: {Digest}\n");

        var (code, _, error) = await Run(sigstore.Trust, "release", "check", root, "--settings", plain);
        Assert.Equal(1, code);
        Assert.Contains($"lists {TestSigstore.Commit} in trusted_release_commits of host.yaml", error);

        var listing = Path.Combine(root, "listing.yaml");
        File.WriteAllText(listing, File.ReadAllText(plain) + $"trusted_release_commits:\n  - {TestSigstore.Commit}\n");
        (code, var output, error) = await Run(sigstore.Trust, "release", "check", root, "--settings", listing);
        Assert.True(code == 0, error);
        Assert.Contains($"attested by https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml@refs/heads/feature-x at the commit {TestSigstore.Commit} " +
            $"(https://github.com/DbDataSync/DbDataKit/commit/{TestSigstore.Commit}), a commit trusted_release_commits lists.", output);

        // settings init writes the list, and refuses a commit that is not a full id
        var path = Path.Combine(root, "etc", "host.yaml");
        (code, _, error) = await Run("settings", "init", "--images", images, "--trusted-release-commit", TestSigstore.Commit.ToUpperInvariant(), "--settings", path);
        Assert.True(code == 0, error);
        Assert.Equal([TestSigstore.Commit], DbDataKit.Host.HostSettingsFile.Load(path).TrustedReleaseCommits);
        (code, _, error) = await Run("settings", "init", "--images", images, "--trusted-release-commit", "abc", "--settings", Path.Combine(root, "other.yaml"));
        Assert.Equal(2, code);
        Assert.Contains("--trusted-release-commit is a full commit id (40 hex digits), not 'abc'", error);
    }

    [Fact]
    public async Task A_rollback_with_no_upgrade_to_roll_back_and_one_while_the_host_service_runs_are_refused()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/var/run/docker.sock"))
        {
            Assert.False(string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_TEST_REQUIRE_DOCKER"), "true", StringComparison.OrdinalIgnoreCase),
                "Docker is required but no engine socket is at /var/run/docker.sock");
            Assert.Skip("no Docker engine socket at /var/run/docker.sock");
        }
        var path = Settings($"schema: host/1\nfolders: {root}\nservices:\n  workspace:\n    image: {Digest}\n");

        var (code, _, error) = await Run("upgrade", "rollback", "--settings", path);
        Assert.Equal(1, code);
        Assert.Equal($"dbdatakit: There is no upgrade to roll back: {Path.Combine(root, "rollback", "rollback.json")} is not there.", error.Trim());

        using (DbDataKit.Host.HostLock.Acquire(root))
        {
            (code, _, error) = await Run("upgrade", "finish", "--settings", path);
            Assert.Equal(1, code);
            Assert.Contains("The host service runs (it holds", error);
        }
    }

    [Fact]
    public async Task The_master_key_exported_with_a_passphrase_is_imported_by_another_host_and_a_missing_passphrase_is_refused()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var first = Directory.CreateDirectory(Path.Combine(root, "first")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(root, "second")).FullName;
        var one = Settings($"schema: host/1\nfolders: {first}\nservices:\n  runner:\n    image: {Digest}\n");
        var two = Path.Combine(second, "host.yaml");
        File.WriteAllText(two, $"schema: host/1\nfolders: {second}\nservices:\n  runner:\n    image: {Digest}\n");
        var file = Path.Combine(root, "master.yaml");

        var (code, output, error) = await RunWith("correct horse battery staple\n", "key", "export", file, "--settings", one);
        Assert.True(code == 0, error);
        Assert.StartsWith($"The host's master key is in {file}, sealed under the passphrase.", output);

        (code, output, error) = await RunWith("correct horse battery staple\n", "key", "import", file, "--settings", two);
        Assert.True(code == 0, error);
        Assert.EndsWith("Restart the host service.", output.Trim());
        Assert.Equal(new DbDataKit.Host.HostMasterKey(Path.Combine(first, "host-keys")).ServiceKey("runner"),
            new DbDataKit.Host.HostMasterKey(Path.Combine(second, "host-keys")).ServiceKey("runner"));

        (code, _, error) = await RunWith("", "key", "export", file, "--settings", one);
        Assert.Equal(2, code);
        Assert.Equal("dbdatakit: the passphrase is the first line of standard input, and none came.", error.Trim());

        (code, _, error) = await RunWith("", "key", "backup", file);
        Assert.Equal(2, code);
        Assert.StartsWith("dbdatakit: key takes rotate, or export or import and a file.", error);
    }

    [Fact]
    public async Task At_a_terminal_the_master_key_s_passphrase_is_asked_without_echo_and_an_export_asks_it_twice()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var first = Directory.CreateDirectory(Path.Combine(root, "first")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(root, "second")).FullName;
        var one = Settings($"schema: host/1\nfolders: {first}\nservices:\n  runner:\n    image: {Digest}\n");
        var two = Path.Combine(second, "host.yaml");
        File.WriteAllText(two, $"schema: host/1\nfolders: {second}\nservices:\n  runner:\n    image: {Digest}\n");
        var file = Path.Combine(root, "master.yaml");

        var (code, text) = await OnTerminal(["key", "export", file, "--settings", one], "correct horse battery staple", "correct horse battery staple");
        Assert.True(code == 0, text);
        Assert.Contains("Passphrase: ", text);
        Assert.Contains("Confirm passphrase: ", text);
        Assert.Contains("sealed under the passphrase", text);
        Assert.DoesNotContain("correct horse", text);

        (code, text) = await OnTerminal(["key", "export", Path.Combine(root, "other.yaml"), "--settings", one], "correct horse battery staple", "another one");
        Assert.Equal(2, code);
        Assert.Contains("the passphrases do not match; nothing done.", text);
        Assert.False(File.Exists(Path.Combine(root, "other.yaml")));

        // an import asks once; the passphrase piped in instead is read as before
        (code, text) = await OnTerminal(["key", "import", file, "--settings", two], "correct horse battery staple");
        Assert.True(code == 0, text);
        Assert.DoesNotContain("Confirm", text);
        Assert.Equal(new DbDataKit.Host.HostMasterKey(Path.Combine(first, "host-keys")).ServiceKey("runner"),
            new DbDataKit.Host.HostMasterKey(Path.Combine(second, "host-keys")).ServiceKey("runner"));
        var (piped, _, error) = await RunWith("correct horse battery staple\n", "key", "import", file, "--settings", two);
        Assert.True(piped == 0, error);
    }

    // runs the host's program on a pseudo-terminal, typing each answer once its prompt is there; returns its exit code and all it wrote there
    private static async Task<(int Code, string Text)> OnTerminal(string[] args, params string[] answers)
    {
        const string Driver = """
            import json, os, pty, select, sys, time
            command, answers = json.loads(sys.argv[1]), json.loads(sys.argv[2])
            pid, fd = pty.fork()
            if pid == 0:
                os.execvp(command[0], command)
            out, typed, deadline = b"", 0, time.time() + 120
            while time.time() < deadline:
                if typed < len(answers) and out.count(b"assphrase: ") > typed:
                    time.sleep(1)  # the program turns echo off as it waits for the first key
                    os.write(fd, answers[typed].encode() + b"\r")
                    typed += 1
                    continue
                ready, _, _ = select.select([fd], [], [], 1)
                if not ready:
                    continue
                try:
                    chunk = os.read(fd, 4096)
                except OSError:
                    break
                if not chunk:
                    break
                out += chunk
            else:
                os.kill(pid, 9)
            _, status = os.waitpid(pid, 0)
            sys.stdout.write(out.decode(errors="replace"))
            sys.exit(os.waitstatus_to_exitcode(status))
            """;
        var program = Path.Combine(AppContext.BaseDirectory, "dbdatakit.dll");
        var start = new System.Diagnostics.ProcessStartInfo("python3") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var word in (string[])["-I", "-c", Driver, System.Text.Json.JsonSerializer.Serialize((string[])["dotnet", program, .. args]), System.Text.Json.JsonSerializer.Serialize(answers)])
            start.ArgumentList.Add(word);
        using var process = System.Diagnostics.Process.Start(start)!;
        var text = await process.StandardOutput.ReadToEndAsync(Cancel);
        var problems = await process.StandardError.ReadToEndAsync(Cancel);
        await process.WaitForExitAsync(Cancel);
        return (process.ExitCode, text + problems);
    }

    private async Task<(int Code, string Output, string Error)> Run(ReleaseTrust trust, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = await HostProgram.RunAsync(args, output, error, Cancel, trust: trust);
        return (code, output.ToString(), error.ToString());
    }

    private const string ConsoleThumbprint = "sha256:3f0c4b1e2d5a6978877665544332211000ffeeddccbbaa998877665544332211";

    [Fact]
    public async Task Join_on_the_installs_own_settings_does_not_refuse_their_console_and_a_console_that_ran_is_refused()
    {
        if (!OperatingSystem.IsLinux()) return;
        var services = string.Join("", new[] { "console", "gateway", "runner", "workspace" }.Select(n => $"  {n}:\n    image: {Digest}\n"));
        var path = Settings($"schema: host/1\nfolders: {root}\nservices:\n{services}");
        var before = File.ReadAllText(path);
        string[] join = ["join", "--console", "https://127.0.0.1:1", "--suite-root", ConsoleThumbprint, "--settings", path, "--token", "-", "--machine", "m1.example.com"];

        var (code, _, error) = await RunWith(DbDataKit.Web.Trust.JoinTokenText.New() + "\n", join);
        Assert.Equal(1, code);
        Assert.Contains("https://127.0.0.1:1 could not be reached", error);
        Assert.Equal(before, File.ReadAllText(path));

        Directory.CreateDirectory(Path.Combine(root, "console"));
        (code, _, error) = await RunWith(DbDataKit.Web.Trust.JoinTokenText.New() + "\n", join);
        Assert.Equal(1, code);
        Assert.Contains("`services.console` runs a console on this machine", error);
    }

    [Theory]
    [InlineData("vm", "create", "--folder", "/nowhere", "--")]
    [InlineData("vm", "create", "--folder", "/nowhere", "--", "upgrade")]
    public async Task Vm_create_takes_only_a_join_after_the_two_dashes(params string[] args)
    {
        if (!OperatingSystem.IsLinux()) return;
        var (code, _, error) = await RunWith("", args);
        Assert.Equal(2, code);
        Assert.Contains("after -- comes the join command", error);
    }

    [Fact]
    public async Task Join_takes_its_token_after_the_option_or_from_standard_input_and_refuses_what_it_cannot_use_before_anything_is_sent()
    {
        var path = Settings($"schema: host/1\nfolders: {root}\nservices:\n  runner:\n    image: {Digest}\n");
        string[] Join(params string[] more) => ["join", "--console", "https://console.example.com:7800", "--suite-root", ConsoleThumbprint, "--settings", path, .. more];

        var (code, _, error) = await RunWith("", ["join", "--console", "https://console.example.com:7800", "--token", "-"]);
        Assert.Equal(2, code);
        Assert.Contains("join needs --console, --token and --suite-root", error);
        (code, _, error) = await RunWith("", ["join", "--console", "http://console:7800", "--token", "-", "--suite-root", ConsoleThumbprint]);
        Assert.Equal(2, code);
        Assert.Contains("--console is 'http://console:7800'", error);
        (code, _, error) = await RunWith("", ["join", "--console", "https://console:7800", "--token", "-", "--suite-root", "sha1:00"]);
        Assert.Equal(2, code);
        Assert.Contains("--suite-root is 'sha1:00', which is not sha256: and 64 hex digits", error);
        if (!OperatingSystem.IsLinux()) return;
        (code, _, error) = await RunWith("not a token\n", Join("--token", "-", "--machine", "m1.example.com"));
        Assert.Equal(2, code);
        Assert.Contains("that is not a join token", error);
        (code, _, error) = await RunWith("", Join("--token", "not-a-token", "--machine", "m1.example.com"));
        Assert.Equal(2, code);
        Assert.Contains("that is not a join token", error);
        (code, _, error) = await RunWith("\n", Join("--token", "-", "--machine", "m1.example.com"));
        Assert.Equal(2, code);
        Assert.Contains("no join token came", error);

        // a console that does not answer: nothing is written into the settings
        var before = File.ReadAllText(path);
        (code, _, error) = await RunWith(DbDataKit.Web.Trust.JoinTokenText.New() + "\n",
            ["join", "--console", "https://127.0.0.1:1", "--suite-root", ConsoleThumbprint, "--settings", path, "--token", "-", "--machine", "m1.example.com"]);
        Assert.Equal(1, code);
        Assert.Contains("this machine did not join the console. https://127.0.0.1:1 could not be reached", error);
        Assert.Equal(before, File.ReadAllText(path));
        // the command as the console prints it, the token after --token, reaches the console the same way
        (code, _, error) = await RunWith("",
            ["join", "--console", "https://127.0.0.1:1", "--suite-root", ConsoleThumbprint, "--settings", path, "--token", DbDataKit.Web.Trust.JoinTokenText.New(), "--machine", "m1.example.com"]);
        Assert.Equal(1, code);
        Assert.Contains("https://127.0.0.1:1 could not be reached", error);
        Assert.Equal(before, File.ReadAllText(path));
    }

    [Fact]
    public async Task A_suite_key_in_a_plain_file_stops_the_start_and_the_join_naming_the_file()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var path = Settings($"schema: host/1\nfolders: {root}\nservices:\n  runner:\n    image: {Digest}\n");
        var plain = Path.Combine(root, "host-keys", "suite", "key.pem");
        Directory.CreateDirectory(Path.GetDirectoryName(plain)!);
        File.WriteAllText(plain, "a plain key");

        var (code, _, error) = await Run("serve", "--settings", path);
        Assert.Equal(1, code);
        Assert.Contains($"{plain} is a suite key in a plain file", error);
        Assert.Contains("Join again", error);

        // the join is refused before the token is read or spent: nothing answers at the address, and the message is the file's
        (code, _, error) = await RunWith("", ["join", "--console", "https://127.0.0.1:1", "--suite-root", ConsoleThumbprint, "--settings", path, "--token", DbDataKit.Web.Trust.JoinTokenText.New(), "--machine", "m1.example.com"]);
        Assert.Equal(1, code);
        Assert.Contains($"{plain} is a suite key in a plain file", error);
        Assert.DoesNotContain("could not be reached", error);
    }

    [Fact]
    public async Task Join_refuses_a_machine_that_runs_its_own_console_or_has_joined_another_naming_the_lines()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var token = DbDataKit.Web.Trust.JoinTokenText.New() + "\n";
        var local = Settings($"schema: host/1\nfolders: {root}\nservices:\n  console:\n    image: {Digest}\n");
        var (code, _, error) = await RunWith(token, ["join", "--console", "https://console.example.com:7800", "--token", "-", "--suite-root", ConsoleThumbprint, "--settings", local]);
        Assert.Equal(1, code);
        Assert.Contains("`services.console` runs a console on this machine", error);

        var joined = Settings($"schema: host/1\nfolders: {root}\nservices:\n  runner:\n    image: {Digest}\nconsole:\n  address: https://first.example.com:7800\n  suite_root: {ConsoleThumbprint}\n  machine: m1.example.com\n");
        (code, _, error) = await RunWith(token, ["join", "--console", "https://second.example.com:7800", "--token", "-", "--suite-root", ConsoleThumbprint, "--machine", "m1.example.com", "--settings", joined]);
        Assert.Equal(1, code);
        Assert.Contains("names the console at https://first.example.com:7800", error);
        Assert.Contains("host forget m1.example.com", error);
    }

    private async Task<(int Code, string Output, string Error)> RunWith(string input, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = await HostProgram.RunAsync(args, output, error, Cancel, input: new StringReader(input));
        return (code, output.ToString(), error.ToString());
    }

    private string Images(string? runner = null, string schema = "dbdatakit-release-images/3")
    {
        var path = Path.Combine(root, "images.json");
        File.WriteAllText(path, $$"""
            {
              "schema": "{{schema}}",
              "version": "2026.12.14.1200",
              "commit": "{{TestSigstore.Commit}}",
              "images": {
                "console": "ghcr.io/example/dbdatakit-console@{{Digest}}",
                "gateway": "ghcr.io/example/dbdatakit-gateway@{{Digest}}",
                "runner": "{{runner ?? "ghcr.io/example/dbdatakit-runner@" + Digest}}",
                "workspace": "ghcr.io/example/dbdatakit-workspace@{{Digest}}",
                "runtime": "ghcr.io/example/dbdatakit-runtime@{{Digest}}",
                "egress": "ghcr.io/example/dbdatakit-egress@{{Digest}}",
                "state": "docker.io/library/postgres@{{Digest}}",
                "host": "ghcr.io/example/dbdatakit-host@{{Digest}}"
              }
            }
            """);
        return path;
    }

    [Fact]
    public async Task Settings_init_writes_the_release_s_images_once_and_then_keeps_the_administrator_s_file()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var path = Path.Combine(root, "etc", "host.yaml");

        var (code, output, error) = await Run("settings", "init", "--images", Images(), "--settings", path);

        Assert.True(code == 0, error);
        Assert.Equal($"Wrote `{path}`: the console, the Gateway, the Runner and the Workspace, each from its image of release 2026.12.14.1200, " +
            $"and their state database in a PostgreSQL container the host starts (docker.io/library/postgres@{Digest}).", output.Trim());
        var settings = DbDataKit.Host.HostSettingsFile.Load(path);
        // by default the host starts the state database from the release's PostgreSQL image and makes every service's login itself
        Assert.Equal(EngineNames.Postgres, settings.State!.Engine);
        Assert.Equal($"docker.io/library/postgres@{Digest}", settings.State.Image);
        Assert.Equal(["console", "gateway", "runner", "workspace"], settings.Services.Select(s => s.Name));
        Assert.Equal($"ghcr.io/example/dbdatakit-runner@{Digest}", settings.Services.Single(s => s.Name == "runner").Image);
        Assert.Equal([7800, 7802], settings.Services.Single(s => s.Name == "console").Publish);
        // the runtime image sandboxed runs start from, from the release too
        Assert.Contains($"runtime: ghcr.io/example/dbdatakit-runtime@{Digest}\n", File.ReadAllText(path));
        // the egress sidecar's image, which the gateway network starts; the file keeps the relay, so naming it starts nothing
        Assert.Contains($"egress: ghcr.io/example/dbdatakit-egress@{Digest}\n", File.ReadAllText(path));
        Assert.Equal(DbDataKit.Host.HostNetwork.Relay, settings.Network);
        // the folder that holds the services' host folders is root's and closed to writes by others, as the host requires
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute, File.GetUnixFileMode(Path.GetDirectoryName(path)!));

        var before = File.ReadAllText(path);
        (code, output, _) = await Run("settings", "init", "--images", Images(), "--settings", path);
        Assert.Equal(0, code);
        Assert.StartsWith($"Kept `{path}`: it is the administrator's, and its services run the images of release 2026.12.14.1200.", output);

        var newer = "ghcr.io/example/dbdatakit-runner@sha256:" + new string('b', 64);
        (code, output, _) = await Run("settings", "init", "--images", Images(runner: newer), "--settings", path);
        Assert.Equal(0, code);
        Assert.Contains("It names other images than release 2026.12.14.1200 for runner; to run this release's, run `dbdatakit upgrade --images", output);
        Assert.Equal(before, File.ReadAllText(path));
    }

    [Fact]
    public async Task Settings_init_refuses_an_image_list_it_cannot_use_naming_the_file_and_writes_nothing()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var path = Path.Combine(root, "host.yaml");

        var (code, _, error) = await Run("settings", "init", "--images", Images(runner: "ghcr.io/example/dbdatakit-runner:latest"), "--settings", path);
        Assert.Equal(1, code);
        Assert.Contains("`images.runner` is 'ghcr.io/example/dbdatakit-runner:latest', which is not an image named by its digest", error);
        Assert.False(File.Exists(path));

        (code, _, error) = await Run("settings", "init", "--images", Images(schema: "dbdatakit-release-images/2"), "--settings", path);
        Assert.Equal(1, code);
        Assert.Contains("images.json: `schema` is 'dbdatakit-release-images/2', and this host reads dbdatakit-release-images/3.", error);

        (code, _, error) = await Run("settings", "init", "--images", Images(schema: "release-images/3"), "--settings", path);
        Assert.Equal(1, code);
        Assert.Contains("images.json: `schema` is 'release-images/3', and this host reads dbdatakit-release-images/3.", error);

        // a release that names no state image
        var images = Images();
        File.WriteAllText(images, File.ReadAllText(images).Replace($",\n    \"state\": \"docker.io/library/postgres@{Digest}\"", ""));
        (code, _, error) = await Run("settings", "init", "--images", images, "--settings", path);
        Assert.Equal(1, code);
        Assert.Contains("`images.state` is missing", error);

        // a state database the host cannot start
        (code, _, error) = await Run("settings", "init", "--images", Images(), "--state-database", EngineNames.SqlServer, "--settings", path);
        Assert.Equal(1, code);
        Assert.Contains("The state database 'sqlserver' is not one the host starts yet", error);
        (code, _, error) = await Run("settings", "init", "--images", Images(), "--state-database", "postgresql", "--settings", path);
        Assert.Equal(1, code);
        Assert.Contains("The state database is one of postgres or none, not 'postgresql'.", error);

        (code, _, error) = await Run("settings", "init", "--settings", path);
        Assert.Equal(2, code);
        Assert.Contains("settings init needs --images", error);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Settings_init_with_no_state_database_writes_no_state_section()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var path = Path.Combine(root, "etc", "host.yaml");

        var (code, output, error) = await Run("settings", "init", "--images", Images(), "--state-database", "none", "--settings", path);

        Assert.True(code == 0, error);
        Assert.EndsWith("and no state database: name yours in its state: section before the first start.", output.Trim());
        Assert.Null(DbDataKit.Host.HostSettingsFile.Load(path).State);
        Assert.DoesNotContain("state:", File.ReadAllText(path));
    }

    [Fact]
    public void On_Windows_the_host_asks_the_secrets_of_the_VM_s_host_s_commands_itself_and_asks_nothing_for_the_others()
    {
        Assert.Equal(("Passphrase for the exported master key: ", true), HostProgram.SecretPrompt(["key", "export", "--out", "key.txt"]));
        Assert.Equal(("Passphrase of the exported master key: ", false), HostProgram.SecretPrompt(["key", "import", "key.txt"]));
        Assert.Equal(("Password of the gateway's state login: ", true), HostProgram.SecretPrompt(["state", "password", "gateway"]));
        Assert.Equal(("Password of sa: ", false), HostProgram.SecretPrompt(["state", "logins", "--admin", "sa"]));
        Assert.Equal(("Join token: ", false), HostProgram.SecretPrompt(["join", "--token", "-"]));
        Assert.Equal(("Secret value: ", true), HostProgram.SecretPrompt(["secret", "set", "dbdatakit:console:smtp:password"]));
        Assert.Equal(("Passphrase for the exported root: ", true), HostProgram.SecretPrompt(["signer", "export-root", @"C:\secure\root.sealed"]));
        Assert.Equal(("Passphrase of the exported root: ", false), HostProgram.SecretPrompt(["signer", "replace-keys", @"C:\secure\root.sealed"]));
        Assert.Null(HostProgram.SecretPrompt(["signer", "status"]));

        // a single-use join token on the command line, and commands that take no secret, are passed as they are
        Assert.Null(HostProgram.SecretPrompt(["join", "--token", "abc"]));
        Assert.Null(HostProgram.SecretPrompt(["status"]));
        Assert.Null(HostProgram.SecretPrompt(["logs", "console"]));
        Assert.Null(HostProgram.SecretPrompt(["secret", "list"]));
    }

    [Fact]
    public void The_Windows_service_starts_with_Windows_after_Hyper_V_s_management_service_and_is_restarted_by_the_service_manager()
    {
        var spec = HostProgram.KeeperServiceSpec(@"C:\Program Files\DbDataKit\dbdatakit.exe", underDotnet: false, ["serve", "--settings", @"C:\ProgramData\DbDataKit\host.yaml"]);
        Assert.Equal(["vmms"], spec.Dependencies);
        Assert.Equal(DbDataKit.Hosting.WindowsService.ServiceStartMode.Automatic, spec.StartMode);
        Assert.NotEmpty(spec.Failure.RestartDelays);
        Assert.Equal(["serve", "--settings", @"C:\ProgramData\DbDataKit\host.yaml"], spec.Arguments);
    }

    [Fact]
    public async Task A_command_that_throws_ends_the_service_with_an_error_and_a_stop_ends_it_cleanly()
    {
        var log = new Microsoft.Extensions.Logging.Abstractions.NullLogger<HostProgramTests>();
        Assert.Equal(0, await ServiceCommand.Run(() => Task.FromResult(0), log));
        Assert.Equal(3, await ServiceCommand.Run(() => Task.FromResult(3), log));
        Assert.Equal(1, await ServiceCommand.Run(() => throw new InvalidOperationException("Sequence contains no elements"), log));
        Assert.Equal(0, await ServiceCommand.Run(() => throw new OperationCanceledException(), log));
    }

    [Fact]
    public async Task Front_show_gives_the_host_on_Windows_the_services_ports_and_header_keys_and_logs_names_the_service_to_print()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var folders = Directory.CreateDirectory(Path.Combine(root, "machine")).FullName;
        var path = Settings($"schema: host/1\nfolders: {folders}\nservices:\n  gateway:\n    image: {Digest}\n    publish: [7820]\n");

        var (code, output, error) = await Run("front", "show", "--settings", path);
        Assert.True(code == 0, error);
        var plan = HostFrontPlan.Parse(output);
        var key = new HostMasterKey(Path.Combine(folders, "host-keys")).ServiceKey("gateway");
        Assert.Equal([DbDataKit.Secrets.Store.HostFrontHeader.KeyFrom(key)], plan.KeysOf("gateway"));
        Assert.Equal([7820], plan.Services.Single().Publish);
        Assert.DoesNotContain(Convert.ToBase64String(key), output);

        (code, _, error) = await Run("front", "list");
        Assert.Equal(2, code);
        Assert.StartsWith("dbdatakit: front takes show,", error);
        (code, _, error) = await Run("front", "served", "suite.example.com=sha256:" + new string('a', 64), "--settings", path);
        Assert.Equal(2, code);

        (code, _, error) = await Run("logs", "--lines", "5");
        Assert.Equal(2, code);
        Assert.StartsWith("dbdatakit: logs takes the service whose output to print: console, gateway, runner, workspace, state, vault or signer.", error);
        (code, _, error) = await Run("logs", "console", "--lines", "0");
        Assert.Equal(2, code);
        Assert.StartsWith("dbdatakit: --lines is a whole number from 1 to", error);
    }

    [Fact]
    public async Task The_seed_commands_answer_only_in_the_keepers_vm_and_name_their_usage()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the seed is applied in the keeper's Linux VM");
        Assert.SkipWhen(new DbDataKit.VmKeeper.GuestSeed().InVm, "this machine is a VM the keeper keeps");
        var (code, _, error) = await Run("seed", "show");
        Assert.Equal(1, code);
        Assert.Contains("is not a VM the keeper keeps", error);
        (code, _, error) = await Run("seed", "list");
        Assert.Equal(2, code);
        Assert.StartsWith("dbdatakit: seed takes show [--json]", error);
        (code, _, error) = await Run("seed", "rollback");
        Assert.Equal(2, code);
        Assert.StartsWith("dbdatakit: seed takes show [--json]", error);
    }

    [Fact]
    public async Task Config_show_prints_the_report_the_console_reads_from_the_settings_on_the_machine()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var folders = Directory.CreateDirectory(Path.Combine(root, "machine")).FullName;
        var path = Settings($"schema: host/1\nfolders: {folders}\nservices:\n  gateway:\n    image: {Digest}\n    publish: [7820]\n  runner:\n    image: {Digest}\n");
        var expected = HostConfigReport.For(HostSettingsFile.Load(path), path);

        var (code, output, error) = await Run("config", "show", "--json", "--settings", path);
        Assert.True(code == 0, error);
        Assert.Equal(expected.ToJsonString(), output.Trim());

        (code, output, error) = await Run("config", "show", "--settings", path);
        Assert.True(code == 0, error);
        Assert.Equal(HostConfigReport.Text(expected), output);

        (code, output, _) = await Run("config", "show", "runner", "--json", "--settings", path);
        Assert.Equal(0, code);
        Assert.Equal(HostConfigReport.For(HostSettingsFile.Load(path), path, ["runner"]).ToJsonString(), output.Trim());

        (code, _, error) = await Run("config", "show", "console", "--settings", path);
        Assert.Equal(1, code);
        Assert.Equal($"dbdatakit: `{path}` names no service 'console': it names gateway, runner.", error.Trim());
        (code, _, error) = await Run("config", "list");
        Assert.Equal(2, code);
        Assert.StartsWith("dbdatakit: config takes show.", error);
    }

    [Fact]
    public async Task Vm_create_refuses_a_release_whose_attestation_is_not_given_before_it_makes_anything()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the keeper's Linux platform is the one made without a hypervisor's API");
        var zip = Path.Combine(root, "dbdatakit-v2026.12.20.0900-linux-x64.zip");
        File.WriteAllText(zip, "the host's program");
        var sums = Path.Combine(root, "SHA256SUMS");
        File.WriteAllText(sums, "0000  dbdatakit-v2026.12.20.0900-linux-x64.zip\n");
        var folder = Path.Combine(root, "vm");

        var (code, _, error) = await Run("vm", "create", "--folder", folder, "--os", "fedora-coreos", "--os-version", "45.20261118.3.1", "--image", Path.Combine(root, "image"),
            "--release", zip, "--release-file", sums);

        Assert.Equal(1, code);
        Assert.Contains("the release's attestation release.sigstore.json is not among its files", error);
        Assert.False(File.Exists(Path.Combine(folder, "vm.json")));
    }
}
