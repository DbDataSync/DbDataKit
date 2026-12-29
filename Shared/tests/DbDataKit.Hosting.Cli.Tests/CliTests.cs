using DbDataKit.Security.Acl;
using DbDataKit.Hosting.Certificates;
using DbDataKit.Hosting.Systemd;
using DbDataKit.Hosting.WindowsService;

namespace DbDataKit.Hosting.Cli.Tests;

public class ServiceCommandTests
{
    private sealed class Elevated(bool value) : IElevationChecker
    {
        public bool IsElevated => value;
    }

    private sealed class RecordingAcl : IAclService
    {
        public List<string> AppliedPaths { get; } = [];

        public bool DirectoryExists(string path) => false;

        public IEnumerable<string> EnumerateFiles(string directory) => [];

        public ObservedAcl? Read(string path) => null;

        public void Apply(string directory, AclSpecification spec) => AppliedPaths.Add(directory);
    }

    private static (ServiceCommand Cmd, InMemoryServiceControlManager Scm, RecordingAcl Acl) Make(bool elevated = true, DbDataKit.Hosting.Startup.SuiteService? startup = null)
    {
        var scm = new InMemoryServiceControlManager();
        var acl = new RecordingAcl();
        var ctx = new ServiceCommandContext
        {
            ServiceName = "Prod",
            BinaryPath = @"C:\Program Files\Prod\current\Prod.exe",
            Layout = DirectoryLayout.ForProduct("Prod", @"C:\PF", @"C:\PD"),
            PrincipalResolver = _ => new WellKnownPrincipalResolver("S-1-5-80-1"),
            SystemdUnit = () => new SystemdUnitOptions { Name = "prod", ExecStart = "/opt/prod/prod" },
            EventLogSource = "Prod",
            Version = "2.0.0",
            StartupService = startup,
        };
        return (new ServiceCommand(ctx, scm, acl, new Elevated(elevated), new InMemoryEventLogSourceRegistrar(), true, _ => Task.CompletedTask), scm, acl);
    }

    [Fact]
    public void Install_defaults_to_virtual_account_and_applies_directory_acls()
    {
        var (cmd, scm, acl) = Make();
        var console = new BufferConsole();
        Assert.Equal(0, cmd.Execute(["install"], console));
        Assert.Equal(@"NT SERVICE\Prod", scm.GetConfig("Prod")!.AccountName);
        var layout = DirectoryLayout.ForProduct("Prod", @"C:\PF", @"C:\PD");
        Assert.Contains(layout[LayoutRole.Secrets].Path, acl.AppliedPaths);
        Assert.DoesNotContain(layout[LayoutRole.Current].Path, acl.AppliedPaths);
        Assert.Contains("installed", console.OutWriter.ToString());
    }

    [Fact]
    public void Context_start_mode_failure_policy_and_data_dir_mapping_are_applied()
    {
        var scm = new InMemoryServiceControlManager();
        var ctx = new ServiceCommandContext
        {
            ServiceName = "Prod",
            BinaryPath = @"C:\Program Files\Prod\Prod.exe",
            EventLogSource = "Prod",
            Layout = DirectoryLayout.ForProduct("Prod", @"C:\PF", @"C:\PD"),
            PrincipalResolver = _ => new WellKnownPrincipalResolver("S-1-5-80-1"),
            StartMode = ServiceStartMode.Automatic,
            Failure = new FailurePolicy([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)], TimeSpan.FromDays(1)),
            DataDirectoryArgument = path => [$"--Prod:DataDirectory={path}"],
        };
        var cmd = new ServiceCommand(ctx, scm, new RecordingAcl(), new Elevated(true), null, false, _ => Task.CompletedTask);
        Assert.Equal(0, cmd.Execute(["install", "--data-dir", @"D:\data"], new BufferConsole()));
        var cfg = scm.GetConfig("Prod")!;
        Assert.Equal(ServiceStartMode.Automatic, cfg.StartMode);
        Assert.Equal(2, cfg.FailureRestartActions);
        Assert.Contains(@"--Prod:DataDirectory=D:\data", cfg.BinaryPathName);
        Assert.DoesNotContain("--data-dir", cfg.BinaryPathName);
    }

    [Fact]
    public void Failing_to_apply_directory_permissions_is_reported_not_thrown()
    {
        var scm = new InMemoryServiceControlManager();
        var ctx = new ServiceCommandContext
        {
            ServiceName = "Prod",
            BinaryPath = @"C:\Prod\Prod.exe",
            EventLogSource = "Prod",
            Layout = DirectoryLayout.ForProduct("Prod", @"C:\PF", @"C:\PD"),
            PrincipalResolver = _ => throw new ArgumentException("no such account"),
        };
        var cmd = new ServiceCommand(ctx, scm, new RecordingAcl(), new Elevated(true), null, true, _ => Task.CompletedTask);
        var console = new BufferConsole();
        Assert.Equal(ExitCodes.Failure, cmd.Execute(["install"], console));
        Assert.NotNull(scm.GetConfig("Prod")); // registered
        Assert.Contains("run 'service install' again", console.ErrorWriter.ToString());
    }

    [Fact]
    public void Install_without_elevation_is_refused_but_dry_run_is_fine()
    {
        var (cmd, scm, _) = Make(elevated: false);
        var console = new BufferConsole();
        Assert.Equal(ExitCodes.NotElevated, cmd.Execute(["install"], console));
        Assert.Empty(scm.Operations);
        Assert.Equal(0, cmd.Execute(["install", "--dry-run"], new BufferConsole()));
        Assert.Empty(scm.Operations);
    }

    [Fact]
    public void Dry_run_prints_plan_and_changes_nothing()
    {
        var (cmd, scm, acl) = Make();
        var console = new BufferConsole();
        Assert.Equal(0, cmd.Execute(["install", "--dry-run"], console));
        Assert.Empty(scm.Operations);
        Assert.Empty(acl.AppliedPaths);
        Assert.Contains("create", console.OutWriter.ToString());
    }

    [Fact]
    public void Password_on_the_command_line_is_rejected()
    {
        var (cmd, scm, _) = Make();
        var console = new BufferConsole();
        Assert.Equal(ExitCodes.Usage, cmd.Execute(["install", "--account", @"CORP\alice", "--password", "hunter2"], console));
        Assert.Empty(scm.Operations);
        Assert.DoesNotContain("hunter2", console.OutWriter + console.ErrorWriter.ToString());
    }

    [Fact]
    public void A_password_piped_in_is_used_and_never_echoed()
    {
        var (cmd, scm, _) = Make();
        var console = new BufferConsole("hunter2");
        Assert.Equal(0, cmd.Execute(["install", "--account", @"CORP\alice"], console));
        Assert.True(scm.LastPasswordSupplied);
        Assert.Empty(console.Prompts);
        Assert.DoesNotContain("hunter2", console.OutWriter.ToString() + console.ErrorWriter);
    }

    [Fact]
    public void At_a_terminal_the_password_is_asked_for_without_echo_and_a_managed_account_is_not_asked()
    {
        var (cmd, scm, _) = Make();
        var console = new BufferConsole { Terminal = _ => "hunter2" };
        Assert.Equal(0, cmd.Execute(["install", "--account", @"CORP\alice"], console));
        Assert.Equal(new[] { @"Password of CORP\alice: " }, console.Prompts);
        Assert.True(scm.LastPasswordSupplied);
        Assert.DoesNotContain("hunter2", console.OutWriter.ToString() + console.ErrorWriter);

        var (managed, _, _) = Make();
        var quiet = new BufferConsole { Terminal = _ => "hunter2" };
        Assert.Equal(0, managed.Execute(["install", "--account", @"CORP\gmsa-svc$"], quiet));
        Assert.Empty(quiet.Prompts);
    }

    [Fact]
    public void Password_stdin_is_refused_as_a_clean_break_naming_how_the_password_is_read()
    {
        var (cmd, scm, _) = Make();
        var console = new BufferConsole("hunter2");
        Assert.Equal(ExitCodes.Usage, cmd.Execute(["install", "--account", @"CORP\alice", "--password-stdin"], console));
        Assert.Contains("does not take --password-stdin", console.ErrorWriter.ToString());
        Assert.Contains("asked for without echo", console.ErrorWriter.ToString());
        Assert.Empty(scm.Operations);
    }

    [Fact]
    public void Explicit_account_without_password_fails()
    {
        var (cmd, _, _) = Make();
        var console = new BufferConsole();
        Assert.Equal(ExitCodes.Failure, cmd.Execute(["install", "--account", @"CORP\alice"], console));
        Assert.Contains("password", console.ErrorWriter.ToString());
    }

    [Fact]
    public void LocalSystem_needs_the_explicit_flag()
    {
        var (cmd, scm, _) = Make();
        Assert.Equal(ExitCodes.Failure, cmd.Execute(["install", "--account", "LocalSystem"], new BufferConsole()));
        Assert.Equal(0, cmd.Execute(["install", "--account", "LocalSystem", "--allow-localsystem"], new BufferConsole()));
        Assert.NotNull(scm.GetConfig("Prod"));
    }

    [Fact]
    public void Start_stop_restart_status_uninstall_lifecycle()
    {
        var (cmd, scm, _) = Make();
        cmd.Execute(["install"], new BufferConsole());
        Assert.Equal(0, cmd.Execute(["start"], new BufferConsole()));
        var status = new BufferConsole();
        Assert.Equal(0, cmd.Execute(["status"], status));
        Assert.Contains("Running", status.OutWriter.ToString());
        Assert.Equal(0, cmd.Execute(["restart"], new BufferConsole()));
        Assert.Equal(0, cmd.Execute(["uninstall"], new BufferConsole()));
        Assert.Null(scm.GetConfig("Prod"));
        Assert.Equal(ExitCodes.Failure, cmd.Execute(["status"], new BufferConsole()));
    }

    [Fact]
    public void Check_reports_failures_when_directories_are_missing()
    {
        var (cmd, _, _) = Make();
        cmd.Execute(["install"], new BufferConsole());
        var console = new BufferConsole();
        Assert.Equal(ExitCodes.Failure, cmd.Execute(["check"], console));
        Assert.Contains("FAIL", console.OutWriter.ToString());
        Assert.Contains("Check: ", console.OutWriter.ToString());
    }

    [Fact]
    public void Check_prints_the_startup_failure_file_of_the_data_folder_or_says_there_is_none()
    {
        var root = Path.Combine(Path.GetTempPath(), "dbdata-check-" + Guid.NewGuid().ToString("N"));
        var data = Path.Combine(root, "runner");
        try
        {
            var (cmd, _, _) = Make(startup: DbDataKit.Hosting.Startup.SuiteServices.Runner);
            var console = new BufferConsole();
            cmd.Execute(["check", "--data-dir", data], console);
            var failureFile = DbDataKit.Hosting.Startup.SuiteServices.Runner.FailureFileIn(Path.Combine(root, "logs"));
            // the file is named by its path in the Runner's logs folder, never by the whole path
            var named = DbDataKit.Hosting.Startup.StartupFailureFile.Name(failureFile, Path.Combine(root, "logs"), DbDataKit.Hosting.Startup.SuiteServices.Runner);
            Assert.EndsWith($"startup-failure-dbdatakit-runner.txt` in the logs folder of the Runner (`dbdatakit-runner`) on `{DbDataKit.Hosting.Startup.ServicePaths.ThisMachine}`", named);
            Assert.Contains($"Startup-failure file: none ({named})", console.OutWriter.ToString());

            // the data folder named for its service has the shared logs folder beside it, as in an install
            Directory.CreateDirectory(Path.GetDirectoryName(failureFile)!);
            File.WriteAllText(failureFile, "Startup of dbdatakit-runner failed at the ports step.\n\nPort 7841 cannot be bound.\n");
            console = new BufferConsole();
            cmd.Execute(["check", "--data-dir", data], console);
            var text = console.OutWriter.ToString();
            Assert.Contains("(the last start failed):", text);
            Assert.Contains("  Port 7841 cannot be bound.", text);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Install_with_the_skip_switch_puts_it_on_the_registered_command_line_and_check_names_the_service()
    {
        var root = Path.Combine(Path.GetTempPath(), "dbdata-skip-" + Guid.NewGuid().ToString("N"));
        var data = Path.Combine(root, "runner");
        try
        {
            var (cmd, scm, _) = Make(startup: DbDataKit.Hosting.Startup.SuiteServices.Runner);
            var console = new BufferConsole();
            Assert.Equal(0, cmd.Execute(["install", "--data-dir", data, "--skip-folder-permissions-check"], console));
            // recorded on the command line the service manager starts the server with, not in a file of the service's folder
            Assert.Contains("--skip-folder-permissions-check", scm.GetConfig("Prod")!.BinaryPathName);
            Assert.False(Directory.Exists(data));

            console = new BufferConsole();
            cmd.Execute(["check", "--data-dir", data], console);
            var text = console.OutWriter.ToString();
            Assert.Contains("[warn] startup.folder-permissions: Prod skips the folder permissions check at every start (--skip-folder-permissions-check on the registered command line)", text);
            // the switch is reported once, as its own line, not as a command line that differs
            Assert.Contains("[ok  ] service.binary-path: Command line matches.", text);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Check_names_the_setting_in_the_settings_file_or_says_the_check_runs()
    {
        var root = Path.Combine(Path.GetTempPath(), "dbdata-skip-" + Guid.NewGuid().ToString("N"));
        var data = Path.Combine(root, "runner");
        try
        {
            var (cmd, _, _) = Make(startup: DbDataKit.Hosting.Startup.SuiteServices.Runner);
            var console = new BufferConsole();
            cmd.Execute(["check", "--data-dir", data], console);
            Assert.Contains("[ok  ] startup.folder-permissions: Prod checks its data folder's owner and access list at every start.", console.OutWriter.ToString());

            Directory.CreateDirectory(data);
            var settings = Path.Combine(data, "server.yaml");
            File.WriteAllText(settings, "listen: https://127.0.0.1:7841\nstartup:\n  skip_folder_permissions_check: true\n");
            console = new BufferConsole();
            cmd.Execute(["check", "--data-dir", data], console);
            Assert.Contains($"[warn] startup.folder-permissions: Prod skips the folder permissions check at every start (startup.skip_folder_permissions_check: true in `server.yaml` in the data folder of the Runner (`dbdatakit-runner`) on `{DbDataKit.Hosting.Startup.ServicePaths.ThisMachine}`)", console.OutWriter.ToString());

            // a value that is not true or false is a failed check naming the file and the line
            File.WriteAllText(settings, "startup:\n  skip_folder_permissions_check: maybe\n");
            console = new BufferConsole();
            Assert.Equal(ExitCodes.Failure, cmd.Execute(["check", "--data-dir", data], console));
            Assert.Contains($"[FAIL] startup.folder-permissions: {settings}, line 2: startup.skip_folder_permissions_check is true or false, not 'maybe'.", console.OutWriter.ToString());
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Check_of_a_product_that_is_not_a_suite_service_prints_no_failure_file()
    {
        var (cmd, _, _) = Make();
        var console = new BufferConsole();
        cmd.Execute(["check"], console);
        Assert.DoesNotContain("Startup-failure file", console.OutWriter.ToString());
    }

    [Fact]
    public void Unit_prints_systemd_unit_and_unknown_verbs_show_usage()
    {
        var (cmd, _, _) = Make();
        var console = new BufferConsole();
        Assert.Equal(0, cmd.Execute(["unit"], console));
        Assert.Contains("NoNewPrivileges=yes", console.OutWriter.ToString());
        Assert.Equal(ExitCodes.Usage, cmd.Execute(["bogus"], new BufferConsole()));
        Assert.Equal(ExitCodes.Usage, cmd.Execute([], new BufferConsole()));
    }

    [Fact]
    public void Elevation_detector_reports_without_throwing() =>
        // Windows asks for an elevated prompt; elsewhere the advice is to use sudo.
        Assert.Contains(OperatingSystem.IsWindows() ? "elevated" : "root", ElevationDetector.Message("x"), StringComparison.OrdinalIgnoreCase);
}

public class CertCommandTests
{
    private static (CertCommand Cmd, string Dir, CertificateOptions Options) Make(TimeProvider? time = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "dbdata-cli-" + Guid.NewGuid().ToString("N"));
        var options = new CertificateOptions { Mode = CertificateMode.SelfSigned, Path = Path.Combine(dir, "s.pfx") };
        var secrets = new InMemorySecretSource();
        var provider = new CertificateProvider(secrets, time: time, fqdnLookup: _ => null);
        return (new CertCommand(options, secrets, provider, time), dir, options);
    }

    [Fact]
    public void Status_does_not_create_and_ensure_does()
    {
        var (cmd, dir, options) = Make();
        try
        {
            var c = new BufferConsole();
            Assert.Equal(ExitCodes.Failure, cmd.Execute(["status"], c));
            Assert.False(File.Exists(options.Path));

            Assert.Equal(0, cmd.Execute(["ensure"], c));
            Assert.True(File.Exists(options.Path));
            Assert.True(File.Exists(Path.ChangeExtension(options.Path!, ".cer")));

            var status = new BufferConsole();
            Assert.Equal(0, cmd.Execute(["status"], status));
            Assert.Contains("Thumbprint", status.OutWriter.ToString());
            Assert.Equal(0, cmd.Execute(["check"], new BufferConsole()));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Check_fails_when_rotation_is_due()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dbdata-cli-" + Guid.NewGuid().ToString("N"));
        try
        {
            var secrets = new InMemorySecretSource();
            var options = new CertificateOptions { Mode = CertificateMode.SelfSigned, Path = Path.Combine(dir, "s.pfx") };
            var now = new CertCommand(options, secrets, new CertificateProvider(secrets, fqdnLookup: _ => null));
            Assert.Equal(0, now.Execute(["ensure"], new BufferConsole()));

            var late = new FixedTime(DateTimeOffset.UtcNow.AddDays(350));
            var later = new CertCommand(options, secrets, new CertificateProvider(secrets, time: late), late);
            var console = new BufferConsole();
            Assert.Equal(ExitCodes.Failure, later.Execute(["check"], console));
            Assert.Contains("ExpiringSoon", console.OutWriter.ToString());
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Show_is_status_and_renew_replaces_the_certificate_now()
    {
        var (cmd, dir, options) = Make();
        try
        {
            Assert.Equal(0, cmd.Execute(["ensure"], new BufferConsole()));
            var shown = new BufferConsole();
            Assert.Equal(0, cmd.Execute(["show"], shown));
            var before = shown.OutWriter.ToString();

            var renewed = new BufferConsole();
            Assert.Equal(0, cmd.Execute(["renew"], renewed));
            Assert.Contains("renewed", renewed.OutWriter.ToString());

            var after = new BufferConsole();
            Assert.Equal(0, cmd.Execute(["show"], after));
            Assert.NotEqual(before, after.OutWriter.ToString()); // new thumbprint and expiry
            Assert.Contains("Thumbprint", after.OutWriter.ToString());
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Renew_is_refused_for_non_self_signed_modes()
    {
        var secrets = new InMemorySecretSource();
        var cmd = new CertCommand(new CertificateOptions { Mode = CertificateMode.Store, Thumbprint = "AB" }, secrets, new CertificateProvider(secrets));
        Assert.Equal(ExitCodes.Usage, cmd.Execute(["renew"], new BufferConsole()));
    }

    [Fact]
    public void Status_reports_a_certificate_that_cannot_be_opened_instead_of_crashing()
    {
        var (_, dir, options) = Make();
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(options.Path!, "not a pfx");
            var secrets = new InMemorySecretSource();
            var cmd = new CertCommand(options, secrets, new CertificateProvider(secrets, fqdnLookup: _ => null));
            var console = new BufferConsole();
            Assert.Equal(ExitCodes.Failure, cmd.Execute(["show"], console));
            Assert.Contains("cannot be opened", console.OutWriter.ToString());
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Unknown_verb_shows_usage()
    {
        var (cmd, _, _) = Make();
        Assert.Equal(ExitCodes.Usage, cmd.Execute(["nope"], new BufferConsole()));
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public void A_registered_verb_runs_with_the_remaining_arguments()
    {
        var (cmd, dir, _) = Make();
        using var _d = new TempDirGuard(dir);
        string[]? seen = null;
        cmd.Verbs.Add("rotate-keys", "  rotate-keys <name>   product verb", (args, _) => { seen = args; return 7; });

        var console = new BufferConsole();
        var rc = cmd.Execute(["ROTATE-KEYS", "a", "b"], console);

        Assert.Equal(7, rc);
        Assert.Equal(["a", "b"], seen!);
    }

    [Fact]
    public void A_registered_verb_replaces_a_built_in_of_the_same_name()
    {
        var (cmd, dir, _) = Make();
        using var _d = new TempDirGuard(dir);
        cmd.Verbs.Add("status", "  status   the product's own", (_, c) => { c.Out.WriteLine("product status"); return 0; });

        var console = new BufferConsole();
        var rc = cmd.Execute(["status"], console);

        Assert.Equal(0, rc);
        Assert.Equal("product status", console.OutWriter.ToString().Trim());
    }

    [Fact]
    public void Unknown_verbs_print_the_usage_including_registered_verbs()
    {
        var (cmd, dir, _) = Make();
        using var _d = new TempDirGuard(dir);
        cmd.Verbs.Add("rotate-keys", "  rotate-keys <name>   product verb", (_, _) => 0);

        var console = new BufferConsole();
        var rc = cmd.Execute(["nonsense"], console);

        Assert.Equal(ExitCodes.Usage, rc);
        var error = console.ErrorWriter.ToString();
        Assert.Contains("Usage: cert <status|show|ensure|renew|check>", error);
        Assert.Contains("rotate-keys <name>   product verb", error);
    }

    [Fact]
    public void Without_registered_verbs_the_usage_is_unchanged()
    {
        var (cmd, dir, _) = Make();
        using var _d = new TempDirGuard(dir);

        Assert.Equal(CertCommand.Usage, cmd.UsageText);
    }

    private sealed class TempDirGuard(string path) : IDisposable
    {
        public void Dispose()
        {
            try { Directory.Delete(path, true); } catch (IOException) { }
        }
    }
}
