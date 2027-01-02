using DbDataKit.Hosting.Startup;
using DbDataKit.Secrets.Cli;
using Microsoft.Extensions.Time.Testing;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Host.Tests;

/// <summary>
/// What the host does with its containers on any platform: what it adopts, replaces, removes and refuses at its start, and how it starts again a
/// container that stops. A fake platform stands in for Docker; <see cref="ServiceHostDockerTests"/> runs the same on Docker.
/// </summary>
public sealed class ServiceHostTests : IDisposable
{
    private const string Image = "sha256:1111111111111111111111111111111111111111111111111111111111111111";
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly string root = Directory.CreateTempSubdirectory("service-host-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private HostSettings Settings(params SuiteService[] services) =>
        new("/var/run/docker.sock", root, [.. services.Select(s => new HostedService(s, Image, []))]) { Prefix = "test", WatchSeconds = 5, MaxRestartDelaySeconds = 40 };

    private FakeContainers Platform() => new() { User = TestAccount.User(root) };


    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task At_its_start_the_host_adopts_a_running_container_of_the_same_settings_and_replaces_one_of_other_settings()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        var settings = Settings(SuiteServices.Console, SuiteServices.Runner);
        var first = await new ServiceHost(settings, platform).StartAsync(Cancel);
        Assert.All(first, s => Assert.Equal(ServiceContainerState.Running, s.State));
        Assert.Equal(2, platform.Created.Count);

        // a host that starts again with the same settings adopts both
        var again = await new ServiceHost(settings, platform).StartAsync(Cancel);
        Assert.Equal(first.Select(s => s.Container), again.Select(s => s.Container));
        Assert.Equal(2, platform.Created.Count);

        // a new image for the runner replaces its container only
        var newer = settings with { Services = [settings.Services[0], settings.Services[1] with { Image = Image.Replace('1', '2') }] };
        var replaced = await new ServiceHost(newer, platform).StartAsync(Cancel);
        Assert.Equal(first[0].Container, replaced[0].Container);
        Assert.NotEqual(first[1].Container, replaced[1].Container);
        Assert.Contains(first[1].Container!, platform.Removed);
    }

    /// <summary>Each service gets its part of the backup set: a folder of its own under <c>backups/</c>, closed to other accounts, mounted in its container.</summary>
    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task Each_service_gets_its_own_backup_folder_closed_to_other_accounts()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        var settings = Settings(SuiteServices.Console, SuiteServices.Runner);

        await new ServiceHost(settings, platform).StartAsync(Cancel);

        var folders = platform.Created.Select(s => s.BackupFolder).ToList();
        Assert.Equal([Path.Combine(root, "backups", "console"), Path.Combine(root, "backups", "runner")], folders);
        Assert.All(folders, f => Assert.Equal(HostFolders.FolderMode, File.GetUnixFileMode(f!)));
    }

    /// <summary>
    /// On the console's machine the host runs the suite's signer before the console: a container of the host's own image running `dbdatakit signer
    /// serve`, with no network, no volume and no published port, its host folder `signer` its one folder. The host starts it again when it stops,
    /// reports it, keeps it at its next start, and rewraps its key ring when the master key is rotated.
    /// </summary>
    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task The_host_runs_the_signer_in_a_container_of_its_own_image_with_no_network_and_its_folder_only()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        var settings = Settings(SuiteServices.Console, SuiteServices.Runner);
        var account = TestAccount.User(root).Split(':');
        HostSigner Signer() => new(settings, platform, "sha256:host", null) { RunsAs = (long.Parse(account[0]), long.Parse(account[1])) };
        var host = new ServiceHost(settings, platform) { Signer = Signer() };

        var started = await host.StartAsync(Cancel);

        var spec = platform.Created[0];
        Assert.Equal("signer", spec.Service);
        Assert.Equal("test-signer", spec.Name);
        Assert.Equal("sha256:host", spec.Image);
        Assert.Equal(TestAccount.User(root), spec.User);
        Assert.Equal(Path.Combine(root, "signer"), spec.HostFolder);
        Assert.Null(spec.Volume);
        Assert.Empty(spec.Networks);
        Assert.Empty(spec.Publish);
        Assert.Equal(["/opt/dbdatakit/dbdatakit", "signer", "serve"], spec.Entrypoint);
        Assert.Equal(["signer", "console", "runner"], platform.Created.Select(c => c.Service));
        Assert.True(Directory.Exists(Path.Combine(root, "signer")));
        Assert.All(started, s => Assert.Equal(ServiceContainerState.Running, s.State));

        var status = (await host.StatusAsync(Cancel)).Single(s => s.Service == "signer");
        Assert.Equal(ServiceContainerState.Running, status.State);
        Assert.Equal("sha256:host", status.Image);

        // stopped, it is started again at the watch's next look; a host that starts again keeps it
        var id = status.Container!;
        platform.Stop(id);
        await host.CheckAsync(Cancel);
        Assert.Equal(2, platform.Starts[id]);
        await new ServiceHost(settings, platform) { Signer = Signer() }.StartAsync(Cancel);
        Assert.Equal(3, platform.Created.Count);
        Assert.DoesNotContain(id, platform.Removed);

        // the master key's rotation: the signer stops, its ring is written again in a helper of its image with its folder, and it starts again
        platform.Exec = (_, command) => command.SequenceEqual(["/opt/dbdatakit/dbdatakit", "signer", "rewrap-keys"]) ? (0, "wrote 1 key(s)", "") : (127, "", "no such command");
        var rewrapped = false;
        Assert.Null(await Signer().RewrapKeysAsync(() => rewrapped = true, Cancel));
        Assert.True(rewrapped);
        var helper = platform.Created[^1];
        Assert.Equal("test-signer-state-reset", helper.Name);
        Assert.Equal(["sleep", "infinity"], helper.Entrypoint);
        Assert.Equal(Path.Combine(root, "signer"), helper.HostFolder);
        Assert.Empty(helper.Networks);
        Assert.Equal(ServiceContainerState.Running, (await platform.FindAsync(id, Cancel))!.State);
        Assert.DoesNotContain(id, platform.Removed);
    }

    /// <summary>
    /// `dbdatakit logs` reads the container under the service's name. A container removed between the look and the read, because the host made the
    /// service's container again, is looked for once more and its successor's output is read; a service with no container left answers nothing.
    /// </summary>
    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task The_logs_of_a_container_made_again_while_they_are_read_are_those_of_the_new_container()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = new LogContainers { User = TestAccount.User(root) };
        var settings = Settings(SuiteServices.Console, SuiteServices.Runner);
        var started = await new ServiceHost(settings, platform).StartAsync(Cancel);
        var host = new ServiceHost(settings, platform);
        var runner = started[1].Container!;

        // the host makes the runner's container again just as its output is asked for
        platform.BeforeTail = id =>
        {
            if (id != runner) return;
            platform.Remove(id);
            platform.Add(new ServiceContainer("again", host.ContainerName(settings.Services[1]), platform.LabelsOf(runner), ServiceContainerState.Running, null, 0));
        };
        Assert.Equal("output of again", await host.LogsAsync(settings.Services[1].Name, 10, Cancel));

        platform.BeforeTail = platform.Remove;
        Assert.Null(await host.LogsAsync(settings.Services[1].Name, 10, Cancel));
    }

    // a platform that keeps output: each container's is its id, read only while the container is there
    private sealed class LogContainers : FakeContainers, IContainerLogs
    {
        private readonly Dictionary<string, IReadOnlyDictionary<string, string>> labels = [];

        public Action<string>? BeforeTail { get; set; }

        public IReadOnlyDictionary<string, string> LabelsOf(string id) => labels[id];

        public void Remove(string id) => RemoveAsync(id, CancellationToken.None).GetAwaiter().GetResult();

        public async Task<string?> TailAsync(string id, int lines, CancellationToken cancel)
        {
            if (await FindAsync(id, cancel) is { } found) labels[id] = found.Labels;
            BeforeTail?.Invoke(id);
            return await FindAsync(id, cancel) is null ? null : $"output of {id}";
        }

        public IAsyncEnumerable<ContainerLogLine> ReadAsync(string id, DateTimeOffset? since, bool follow, CancellationToken cancel) => throw new NotSupportedException();
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task The_host_removes_the_containers_of_services_the_machine_no_longer_runs_and_leaves_others_alone()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        var started = await new ServiceHost(Settings(SuiteServices.Console, SuiteServices.Workspace), platform).StartAsync(Cancel);
        platform.Add(new ServiceContainer("someone-else", "test-gateway", new Dictionary<string, string>(), ServiceContainerState.Running, null, 0));

        var statuses = await new ServiceHost(Settings(SuiteServices.Console, SuiteServices.Gateway), platform).StartAsync(Cancel);

        Assert.Contains(started[1].Container!, platform.Removed);
        Assert.DoesNotContain("someone-else", platform.Removed);
        Assert.Equal($"a container named test-gateway is on fake and the host did not make it; remove it or rename it.", statuses[1].Problem);
        Assert.Null(statuses[1].Container);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task An_image_that_runs_as_root_is_not_started_and_the_others_are()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        platform.Users[Image.Replace('1', '3')] = "0:0";
        var settings = Settings(SuiteServices.Console, SuiteServices.Runner);
        settings = settings with { Services = [settings.Services[0], settings.Services[1] with { Image = Image.Replace('1', '3') }] };

        var statuses = await new ServiceHost(settings, platform).StartAsync(Cancel);

        Assert.Equal(ServiceContainerState.Running, statuses[0].State);
        Assert.Contains("runs as '0:0'; the host runs a service only as the numbered account other than root", statuses[1].Problem);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task The_container_that_uses_the_most_is_restarted_when_the_containers_fill_the_session_s_memory()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        var host = new ServiceHost(Settings(SuiteServices.Console, SuiteServices.Runner), platform);
        var started = await host.StartAsync(Cancel);
        var console = started[0].Container!;
        var runner = started[1].Container!;
        platform.SessionBytes = 4000;
        platform.Usage[console] = 500;
        platform.Usage[runner] = 3300;

        // two looks over 90 percent are not enough; the third stops the Runner's container, and the look after it starts it again
        await host.CheckAsync(Cancel);
        await host.CheckAsync(Cancel);
        Assert.Equal(1, platform.Starts[runner]);
        await host.CheckAsync(Cancel);
        await host.CheckAsync(Cancel);
        Assert.Equal(2, platform.Starts[runner]);
        Assert.Equal(1, platform.Starts[console]);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task The_host_of_the_console_s_machine_tries_its_refused_join_again_after_a_wait_that_doubles_and_joins_once_the_console_takes_it()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var now = DateTimeOffset.UtcNow;
        using var suiteRoot = DbDataKit.Trust.SuiteRoot.Create("console-test", now.AddDays(-1), DbDataKit.Trust.LocalSuiteIssuer.TestDomain);
        using var authority = suiteRoot.MakeAuthority(now.AddDays(-1));
        var platform = Platform();
        platform.Exec = (_, command) => command.Contains("invite")
            ? (0, $$$"""{"data":{"token":"k7d2mq4x5vbn6r3ta2wq4zj7pa","suite_root":"{{{DbDataKit.Web.Trust.Thumbprints.Format(authority.Fingerprint)}}}","console":"https://console:7802"}}""", "")
            : (127, "", "no such command");
        var clock = new FakeTimeProvider(now);
        var settings = Settings(SuiteServices.Console);
        // the console refuses the join while the signer holds the machine's certificate, and takes it once the machine is forgotten
        var forgotten = false;
        var tries = 0;
        var join = new ConsoleMachineJoin(settings, platform, DbDataKit.Web.Trust.ConsoleSigningKey.Generate, "console-1.example.com", (_, _, _, machine, _, request, _) =>
        {
            tries++;
            if (!forgotten)
                throw new DbDataKit.Web.Trust.HostJoinException("The console did not issue this machine's certificate. The token is spent: forget the machine, then make a new command and run it.", refused: true);
            using var certificate = authority.Issue(request, DbDataKit.Trust.SuiteName.Of(DbDataKit.Trust.LocalSuiteIssuer.TestDomain, DbDataKit.Trust.SuiteKinds.Host, null, "h-1"), [machine], [], now);
            return Task.FromResult(new DbDataKit.Web.Trust.HostJoinAnswer("console-test", "console", machine, [], new DbDataKit.Trust.SuiteIssued(Convert.ToBase64String(certificate.RawData),
                Convert.ToBase64String(authority.Issuing.RawData), Convert.ToBase64String(authority.Root.RawData),
                DbDataKit.Trust.PublishedPolicy.Sign(authority, 1, now, DbDataKit.Trust.TrustPolicy.Read("schema: trust-policy/1\n", "trust-policy.yaml"), [], null))));
        });
        var host = new ServiceHost(settings, platform, clock: clock) { OwnJoin = join };
        await host.StartAsync(Cancel);

        // a refused join is tried again after 5 seconds, then 10, 20 and 40, the most, so a token is not spent at every look
        await host.CheckAsync(Cancel);
        Assert.Equal(1, tries);
        var waits = new List<int>();
        for (var i = 0; i < 5; i++)
        {
            var before = tries;
            var waited = 0;
            while (tries == before)
            {
                clock.Advance(TimeSpan.FromSeconds(1));
                waited++;
                await host.CheckAsync(Cancel);
            }
            waits.Add(waited);
        }
        Assert.Equal([5, 10, 20, 40, 40], waits);

        // once the machine is forgotten, the host's next try joins, and a host that holds its certificate tries no more
        forgotten = true;
        clock.Advance(TimeSpan.FromSeconds(40));
        await host.CheckAsync(Cancel);
        using (var held = settings.SuiteTrust().Certificate()) Assert.NotNull(held);
        var joined = tries;
        clock.Advance(TimeSpan.FromSeconds(300));
        await host.CheckAsync(Cancel);
        Assert.Equal(joined, tries);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_container_that_stops_is_started_again_at_once_then_after_a_wait_that_doubles()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-12T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var host = new ServiceHost(Settings(SuiteServices.Runner), platform, clock: clock);
        var id = (await host.StartAsync(Cancel))[0].Container!;
        Assert.Equal(1, platform.Starts[id]);

        platform.Stop(id);
        await host.CheckAsync(Cancel);
        Assert.Equal(2, platform.Starts[id]);

        // it stops again at once: the next start waits 5 seconds, then 10, then 20, then 40, the most
        var waits = new List<int>();
        for (var i = 0; i < 5; i++)
        {
            platform.Stop(id);
            var before = platform.Starts[id];
            var waited = 0;
            while (platform.Starts[id] == before)
            {
                clock.Advance(TimeSpan.FromSeconds(1));
                waited++;
                await host.CheckAsync(Cancel);
            }
            waits.Add(waited);
        }
        Assert.Equal([5, 10, 20, 40, 40], waits);

        // a container that has run for the longest wait counts as well again: its next stop is started at once
        clock.Advance(TimeSpan.FromSeconds(41));
        await host.CheckAsync(Cancel);
        platform.Stop(id);
        var count = platform.Starts[id];
        await host.CheckAsync(Cancel);
        Assert.Equal(count + 1, platform.Starts[id]);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_container_that_is_gone_is_made_again()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        var host = new ServiceHost(Settings(SuiteServices.Runner), platform);
        var id = (await host.StartAsync(Cancel))[0].Container!;
        await platform.RemoveAsync(id, Cancel);

        await host.CheckAsync(Cancel);

        var status = Assert.Single(await host.StatusAsync(Cancel));
        Assert.NotEqual(id, status.Container);
        Assert.Equal(ServiceContainerState.Running, status.State);
    }

    // the console's answers to the host's commands, as `--format json` writes them
    private static (int, string, string) ConsoleAnswer(object data, int exit = 0, string[]? errors = null) =>
        (exit, System.Text.Json.JsonSerializer.Serialize(new { schema = "dbdatakit-console.output/1", exit_code = exit, ok = exit == 0, data, messages = Array.Empty<string>(), errors = errors ?? [] }), "");

    private const string Request = "# a join request\nschema: join-request/1\nconsole: https://console:7800\n";

    // a console that lists the servers whose ids are in `listed`, each at an address that names it, and makes a request for each invite, counting
    // the invites; each service tells its instance id with `server id`, its name unless `ids` gives another
    private static Func<string, IReadOnlyList<string>, (int, string, string)> Console(List<string> listed, List<string> invites, Dictionary<string, string>? ids = null, Dictionary<string, string>? addresses = null) => (_, command) =>
    {
        if (command[1] == "server" && command[2] == "id")
        {
            var service = command[0]["dbdatakit-".Length..];
            return ConsoleAnswer(new { id = ids?.GetValueOrDefault(service) ?? service });
        }
        if (command[1] == "instance")
            return ConsoleAnswer(new { instances = listed.Select(l => new { id = l, name = l, url = addresses?.GetValueOrDefault(l) ?? $"https://{l}:7840/", fingerprint = "x" }) });
        if (command[1] != "setup") return (2, "", "unknown");
        var answer = ConsoleAnswer(new { request = Request + $"# {invites.Count}\n", command = "...", product = command[3] });
        invites.Add(command[3]);
        return answer;
    };

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task The_host_writes_a_service_s_join_request_from_the_console_into_its_host_folder_before_it_starts_it()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        List<string> listed = [], invites = [];
        platform.Exec = Console(listed, invites);
        platform.BeforeStart = id => platform.Started.Add((id, File.Exists(Path.Combine(root, "runner", "join-request.yaml"))));

        var statuses = await new ServiceHost(Settings(SuiteServices.Console, SuiteServices.Runner), platform).StartAsync(Cancel);

        // the console started first, without a request; the runner after its request was written
        Assert.Equal([(statuses[0].Container!, false), (statuses[1].Container!, true)], platform.Started);
        Assert.Equal(["runner"], invites);
        var (console, command) = platform.Commands.Last();
        Assert.Equal(statuses[0].Container, console);
        Assert.Equal(["dbdatakit-console", "setup", "invite", "runner", "--url", "https://console:7800", "--minutes", "15", "--format", "json"], command);
        var request = Path.Combine(root, "runner", "join-request.yaml");
        Assert.StartsWith(Request, File.ReadAllText(request));
        var (_, uid, gid, mode) = HostFolders.Stat(request);
        Assert.Equal(TestAccount.User(root), $"{uid}:{gid}");
        Assert.Equal(0x180, mode);   // 0600
        Assert.Equal([], Directory.GetFiles(Path.Combine(root, "runner"), "*.tmp"));

        // the runner joined and took its request: a host that starts again asks the console and writes nothing
        File.Delete(request);
        listed.Add("runner");
        platform.Stop(statuses[1].Container!);
        await new ServiceHost(Settings(SuiteServices.Console, SuiteServices.Runner), platform).StartAsync(Cancel);
        Assert.Equal(["runner"], invites);
        Assert.False(File.Exists(request));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task With_a_console_on_another_machine_each_service_joins_by_a_token_the_host_asks_for_and_a_service_added_later_joins_with_no_command()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        // no console runs here: each service tells its id, and the console on the other machine is asked through the host's signed requests
        platform.Exec = (_, command) => ConsoleAnswer(new { id = command[0]["dbdatakit-".Length..] });
        var remote = new HostConsole(new Uri("https://console.example.com:7800"), new string('c', 64), "m1.example.com");
        List<string> asked = [];
        var listed = new HashSet<string>();
        var joins = new RemoteServiceJoins(remote, (service, id, _) =>
        {
            asked.Add($"{service.Name}:{service.Group}:{id}");
            return Task.FromResult(id is not null && listed.Contains(id)
                ? new DbDataKit.Web.Trust.HostTokenAnswer(true, null, null)
                : new DbDataKit.Web.Trust.HostTokenAnswer(false, DbDataKit.Web.Trust.JoinTokenText.New(), DateTimeOffset.UtcNow.AddMinutes(15)));
        });
        HostSettings Remote(params SuiteService[] services) => Settings(services) with { Console = remote };

        var statuses = await new ServiceHost(Remote(SuiteServices.Runner), platform) { RemoteJoins = joins }.StartAsync(Cancel);
        Assert.Null(Assert.Single(statuses).Problem);
        Assert.Equal(["runner::"], asked);
        var request = DbDataKit.Web.Trust.JoinRequestFile.Read(Path.Combine(root, "runner", "join-request.yaml"))!;
        Assert.Equal(new Uri("https://console.example.com:7800"), request.Console);
        Assert.Equal(new Uri("https://m1.example.com:7840"), request.Address);
        Assert.Equal(new string('c', 64), request.SuiteRoot);

        // the runner joined: a host that starts again asks with its id and writes nothing
        File.Delete(Path.Combine(root, "runner", "join-request.yaml"));
        listed.Add("runner");
        var again = new ServiceHost(Remote(SuiteServices.Runner), platform) { RemoteJoins = joins };
        Assert.Null(Assert.Single(await again.StartAsync(Cancel)).Problem);
        Assert.Equal(["runner::", "runner::runner"], asked);
        Assert.False(File.Exists(Path.Combine(root, "runner", "join-request.yaml")));

        // a Gateway added to the settings later is joined at the host's next start, with no command
        var later = await new ServiceHost(Remote(SuiteServices.Gateway, SuiteServices.Runner), platform) { RemoteJoins = joins }.StartAsync(Cancel);
        Assert.All(later, s => Assert.Null(s.Problem));
        Assert.Equal(new Uri("https://m1.example.com:7822"), DbDataKit.Web.Trust.JoinRequestFile.Read(Path.Combine(root, "gateway", "join-request.yaml"))!.Address);
        Assert.Contains("gateway::", asked);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_console_on_another_machine_that_refuses_a_service_leaves_it_unjoined_and_the_watch_asks_again()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        platform.Exec = (_, command) => ConsoleAnswer(new { id = command[0]["dbdatakit-".Length..] });
        var remote = new HostConsole(new Uri("https://console.example.com:7800"), new string('c', 64), "m1.example.com");
        var tries = 0;
        var joins = new RemoteServiceJoins(remote, (_, _, _) =>
        {
            tries++;
            throw new DbDataKit.Web.Trust.HostJoinException("https://console.example.com:7800 refused: the workspace is not among the services the token names (runner).", refused: true);
        });
        var host = new ServiceHost(Settings(SuiteServices.Workspace) with { Console = remote }, platform) { RemoteJoins = joins };
        Assert.Null(Assert.Single(await host.StartAsync(Cancel)).Problem);
        Assert.False(File.Exists(Path.Combine(root, "workspace", "join-request.yaml")));
        await host.CheckAsync(Cancel);
        Assert.True(tries >= 2, $"the console was asked {tries} times");
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_Runner_s_group_is_written_into_its_server_yaml_before_it_starts_it_joins_by_a_token_for_the_group_and_its_login_names_the_group()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        List<string> listed = [], invites = [];
        platform.Exec = Console(listed, invites);
        var file = Path.Combine(root, "runner", "server.yaml");
        string? groupAtStart = null;
        platform.BeforeStart = id => { if (platform.Created.Last().Service == "runner") groupAtStart = ServerGroup.Read(file); };
        var settings = Settings(SuiteServices.Console) with { Services = [.. Settings(SuiteServices.Console).Services, new HostedService(SuiteServices.Runner, Image, []) { Group = "eu" }] };

        var statuses = await new ServiceHost(settings, platform).StartAsync(Cancel);

        Assert.All(statuses, s => Assert.Null(s.Problem));
        Assert.Equal("eu", groupAtStart);
        var (_, uid, gid, mode) = HostFolders.Stat(file);
        Assert.Equal((TestAccount.User(root), 0x180), ($"{uid}:{gid}", mode));
        Assert.Contains(platform.Commands, c => c.Command.SequenceEqual(["dbdatakit-console", "setup", "invite", "runner", "--group", "eu", "--url", "https://console:7800", "--minutes", "15", "--format", "json"]));
        Assert.Equal("dbdatakit_runner_eu", HostStateServer.LoginOf(settings.Services.Single(s => s.Service == SuiteServices.Runner)));

        // a line the Runner keeps is left as it is: its state section is written below the group by the Runner itself
        File.AppendAllText(file, "state:\n  engine: postgres\n");
        platform.Stop(statuses[1].Container!);
        Assert.All(await new ServiceHost(settings, platform).StartAsync(Cancel), s => Assert.Null(s.Problem));
        Assert.Contains("state:\n  engine: postgres", File.ReadAllText(file));

        // another group in the host's settings stops the Runner's start, naming the file, the setting and the ways out
        platform.Stop(statuses[1].Container!);
        var west = settings with { Services = [settings.Services[0], settings.Services[1] with { Group = "west" }] };
        var refused = (await new ServiceHost(west, platform).StartAsync(Cancel)).Single(s => s.Service == "runner");
        Assert.Contains($"its {file} says `group: eu` and `services.runner.group` of the host's settings says west; a Runner never changes its group", refused.Problem);
        Assert.Contains("Set `services.runner.group` of the host's settings back to eu", refused.Problem);
        Assert.Equal("eu", ServerGroup.Read(file));

        // a Runner that already keeps its state as main, with no group line, is not moved either
        File.WriteAllText(file, "state:\n  engine: postgres\n");
        Assert.Contains("names a state database and no group, so the Runner keeps its state as the group main",
            (await new ServiceHost(west, platform).StartAsync(Cancel)).Single(s => s.Service == "runner").Problem);
        Assert.Null(ServerGroup.Read(file));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task In_a_state_container_the_host_makes_a_Runner_s_login_for_its_group()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        var state = new FakeState();
        state.Serve(platform);
        var settings = Settings() with
        {
            Services = [new HostedService(SuiteServices.Runner, Image, []) { Group = "eu" }],
            State = new HostStateDatabase(EngineNames.Postgres, HostStateDatabase.ContainerConnection) { Image = StateImage },
        };

        Assert.Null(Assert.Single(await new ServiceHost(settings, platform).StartAsync(Cancel)).Problem);

        Assert.Equal(["dbdatakit_runner_eu"], state.Logins.Keys);
        Assert.Contains("-- the runner's login dbdatakit_runner_eu", HostStateServer.Grants(new HostStateDatabase(EngineNames.Postgres, "Host=db;Database=suite"), "runner", "eu")[0]);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task The_host_reads_a_Runner_s_server_yaml_without_following_a_link_the_Runner_put_there()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        var secret = Path.Combine(root, "secret.txt");
        File.WriteAllText(secret, "group: other\nnot the runner's\n");
        var settings = Settings(SuiteServices.Runner);
        // the first start makes the host folder; then the Runner puts a link where its settings file is
        platform.Stop((await new ServiceHost(settings, platform).StartAsync(Cancel))[0].Container!);
        var file = Path.Combine(root, "runner", "server.yaml");
        File.Delete(file);
        File.CreateSymbolicLink(file, secret);

        var status = Assert.Single(await new ServiceHost(settings, platform).StartAsync(Cancel));

        Assert.Contains("is a link", status.Problem);
        Assert.Equal("group: other\nnot the runner's\n", File.ReadAllText(secret));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task The_host_knows_a_joined_service_by_its_instance_id_and_not_by_an_address_that_names_it()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        List<string> listed = [], invites = [];
        var ids = new Dictionary<string, string> { ["runner"] = "runner-here" };
        // the console lists another machine's Runner, which also answers at https://runner:7840 since its container is named the same
        var addresses = new Dictionary<string, string> { ["runner-elsewhere"] = "https://runner:7840/" };
        listed.Add("runner-elsewhere");
        platform.Exec = Console(listed, invites, ids, addresses);
        var host = new ServiceHost(Settings(SuiteServices.Console, SuiteServices.Runner), platform);

        var runner = (await host.StartAsync(Cancel))[1].Container!;

        // this machine's Runner is not the one the console lists: it gets a join request before its first start
        Assert.Equal(["runner"], invites);
        var request = Path.Combine(root, "runner", "join-request.yaml");
        Assert.True(File.Exists(request));

        // it joined; the console lists it under its id at another address. The watch learns its id, and a host that starts it again finds it
        File.Delete(request);
        listed.Add("runner-here");
        addresses["runner-here"] = "https://10.1.2.3:7840/";
        await host.CheckAsync(Cancel);
        platform.Stop(runner);
        await host.CheckAsync(Cancel);
        Assert.Equal(["runner"], invites);
        Assert.False(File.Exists(request));

        // a running Runner that the console does not list under its id gets a request and is started again to join, although the console lists a
        // server at an address that names it
        listed.Remove("runner-here");
        var starts = platform.Starts[runner];
        await new ServiceHost(Settings(SuiteServices.Console, SuiteServices.Runner), platform).StartAsync(Cancel);
        Assert.Equal(["runner", "runner"], invites);
        Assert.Equal(starts + 1, platform.Starts[runner]);
        Assert.Contains(platform.Commands, c => c.Id == runner && c.Command.SequenceEqual(["dbdatakit-runner", "server", "id", "--format", "json"]));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_request_still_waiting_is_left_for_the_service_and_one_whose_token_has_ended_is_replaced()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        List<string> listed = [], invites = [];
        platform.Exec = Console(listed, invites);
        var host = new ServiceHost(Settings(SuiteServices.Console, SuiteServices.Workspace), platform);
        var workspace = (await host.StartAsync(Cancel))[1].Container!;
        var request = Path.Combine(root, "workspace", "join-request.yaml");
        Assert.Equal(["workspace"], invites);

        // the workspace stops before it joined: its request is younger than the token, so it is left for its next start
        platform.Stop(workspace);
        await host.CheckAsync(Cancel);
        Assert.Equal(["workspace"], invites);

        // a request older than the token's 15 minutes is replaced by a new one: a host that starts again learns the workspace's id once it runs,
        // finds the console does not list it, and starts it again with the new request
        File.SetLastWriteTimeUtc(request, DateTime.UtcNow.AddMinutes(-16));
        platform.Stop(workspace);
        var again = new ServiceHost(Settings(SuiteServices.Console, SuiteServices.Workspace), platform);
        await again.StartAsync(Cancel);
        Assert.Equal(["workspace"], invites);
        var starts = platform.Starts[workspace];
        await again.CheckAsync(Cancel);
        Assert.Equal(["workspace", "workspace"], invites);
        Assert.EndsWith("# 1\n", File.ReadAllText(request));
        Assert.Equal(starts + 1, platform.Starts[workspace]);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_service_started_while_the_console_is_not_ready_is_joined_and_started_again_once_it_is()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        List<string> listed = [], invites = [];
        platform.Exec = Console(listed, invites);
        platform.Health = "starting";
        var host = new ServiceHost(Settings(SuiteServices.Console, SuiteServices.Gateway) with { JoinWaitSeconds = 0 }, platform);

        var statuses = await host.StartAsync(Cancel);

        Assert.Equal(ServiceContainerState.Running, statuses[1].State);
        Assert.Empty(invites);
        var gateway = statuses[1].Container!;
        Assert.Equal(1, platform.Starts[gateway]);

        // the console's health check passes: the watch writes the Gateway's request and starts the Gateway again, once
        platform.Health = "healthy";
        await host.CheckAsync(Cancel);
        Assert.Equal(["gateway"], invites);
        Assert.Equal(2, platform.Starts[gateway]);
        Assert.True(File.Exists(Path.Combine(root, "gateway", "join-request.yaml")));
        listed.Add("gateway");
        await host.CheckAsync(Cancel);
        Assert.Equal(2, platform.Starts[gateway]);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_console_command_that_fails_does_not_keep_the_service_from_starting_and_the_watch_tries_again()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        List<string> listed = [], invites = [];
        var answer = Console(listed, invites);
        var failing = true;
        platform.Exec = (id, command) => failing && command[1] == "setup" ? ConsoleAnswer(new { }, 1, ["The console in /data has no certificate yet."]) : answer(id, command);
        var log = new ListLogger();
        var host = new ServiceHost(Settings(SuiteServices.Console, SuiteServices.Runner), platform, log);

        var statuses = await host.StartAsync(Cancel);

        Assert.Equal(ServiceContainerState.Running, statuses[1].State);
        Assert.Contains(log.Entries, e => e.Message.Contains("could not join the runner") && e.Exception!.Message.Contains("exited with 1: The console in /data has no certificate yet."));
        failing = false;
        await host.CheckAsync(Cancel);
        Assert.Equal(["runner"], invites);
        Assert.Equal(2, platform.Starts[statuses[1].Container!]);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task The_only_variables_of_a_service_the_host_serves_no_endpoint_are_the_machine_s_name_and_its_backup_folder_the_Gateway_s_management_API_listens_on_the_container_s_addresses_by_its_image()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        await new ServiceHost(Settings([.. SuiteServices.All]), platform).StartAsync(Cancel);
        Assert.Equal(4, platform.Created.Count);
        Assert.All(platform.Created, s => Assert.Equal([$"DBDATAKIT_HOST_MACHINE={Environment.MachineName.ToLowerInvariant()}", "DBDATAKIT_BACKUP=/backup"],
            DockerServiceContainers.Body(s)["Env"]!.AsArray().Select(v => v!.GetValue<string>())));
    }

    private const string StateImage = "postgres@sha256:2222222222222222222222222222222222222222222222222222222222222222";

    /// <summary>
    /// A state container and the services' stores in memory: the logins psql makes or changes with their verifiers, and the passwords each service's
    /// <c>secret set</c> stores, by container.
    /// </summary>
    private sealed class FakeState
    {
        public Dictionary<string, string> Logins { get; } = [];
        public Dictionary<string, string> Stored { get; } = [];
        // the containers whose store holds the mark of a password change not finished
        public HashSet<string> Changing { get; } = [];
        public List<string> Sql { get; } = [];

        // what `secret list dbdatakit:server:state:host` prints for the store of the container
        public (int, string, string) List(string id)
        {
            var lines = (Stored.ContainsKey(id) ? $"{HostStateServer.PasswordSecret}  written 2026-12-14 10:00 UTC  key k1\n" : "")
                + (Changing.Contains(id) ? $"{HostStateServer.ChangingSecret}  written 2026-12-14 10:00 UTC  key k1\n" : "");
            return (0, lines, lines.Length > 0 ? "" : "no secrets found.");
        }

        public void Serve(FakeContainers platform)
        {
            platform.Volumes[StateImage] = ["/var/lib/postgresql/data"];
            platform.Exec = (id, command) => command[0] switch
            {
                "pg_isready" => (0, "", ""),
                _ when command[1] == "secret" && command[2] == "list" => List(id),
                _ when command is [_, "secret", "delete", HostStateServer.ChangingSecret, ..] => (0, Changing.Remove(id) ? "deleted" : "", ""),
                _ => (127, "", "no such command"),
            };
            platform.ExecInput = (id, command, input) =>
            {
                if (command[0] == "psql")
                {
                    // the way back's runs of psql set the session's limits first
                    if (input.StartsWith(PsqlInContainer.Limits, StringComparison.Ordinal)) input = input[PsqlInContainer.Limits.Length..];
                    Sql.Add(input);
                    var asked = System.Text.RegularExpressions.Regex.Match(input, "^SELECT 'present' FROM pg_roles WHERE rolname = '([a-z_]+)';");
                    if (asked.Success) return (0, Logins.ContainsKey(asked.Groups[1].Value) ? "present\n" : "", "");
                    if (input.StartsWith("SELECT 'present' FROM pg_database WHERE datname = 'dbdatakit';", StringComparison.Ordinal)) return (0, "present\n", "");
                    foreach (System.Text.RegularExpressions.Match set in System.Text.RegularExpressions.Regex.Matches(input, "ALTER ROLE ([a-z_]+) LOGIN PASSWORD '([^']+)'"))
                        Logins[set.Groups[1].Value] = set.Groups[2].Value;
                    return (0, "", "");
                }
                if (command is [_, "secret", "set", HostStateServer.ChangingSecret, ..])
                {
                    Changing.Add(id);
                    return (0, "", "");
                }
                if (command is [_, "secret", "set", "dbdatakit:server:state:host", ..])
                {
                    Stored[id] = input.TrimEnd('\n');
                    return (0, "stored dbdatakit:server:state:host\n", "");
                }
                return (127, "", "no such command");
            };
        }
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task With_a_state_image_the_host_starts_the_state_database_and_makes_each_service_s_login_with_its_password_in_the_service_s_store()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        var state = new FakeState();
        state.Serve(platform);
        var settings = Settings(SuiteServices.Runner, SuiteServices.Workspace) with { State = new HostStateDatabase(EngineNames.Postgres, HostStateDatabase.ContainerConnection) { Image = StateImage } };

        var statuses = await new ServiceHost(settings, platform).StartAsync(Cancel);

        // the state container: its image's volume, one network per service, and each service also joins the network it shares with it alone
        var spec = Assert.Single(platform.StateCreated);
        Assert.Equal(("test-state", "/var/lib/postgresql/data"), (spec.Name, spec.DataPath));
        Assert.Equal(["test-state-runner", "test-state-workspace"], spec.Networks);
        Assert.Contains("test-state-runner", platform.Created.Single(s => s.Service == "runner").Networks);
        Assert.DoesNotContain("test-state-runner", platform.Created.Single(s => s.Service == "workspace").Networks);
        Assert.Contains(state.Sql, sql => sql.Contains("CREATE DATABASE dbdatakit", StringComparison.Ordinal));

        // each login's verifier is of the password the service's store holds, and the password itself never went to the database
        Assert.Equal(["dbdatakit_runner_main", "dbdatakit_workspace_main"], state.Logins.Keys.Order());
        foreach (var (service, login) in new[] { (statuses[0], "dbdatakit_runner_main"), (statuses[1], "dbdatakit_workspace_main") })
        {
            var password = state.Stored[service.Container!];
            var verifier = state.Logins[login];
            var salt = Convert.FromBase64String(verifier.Split('$')[1].Split(':')[1]);
            Assert.Equal(HostStateServer.ScramVerifier(password, salt), verifier);
            Assert.DoesNotContain(state.Sql, sql => sql.Contains(password, StringComparison.Ordinal));
        }
        Assert.Contains(state.Sql, sql => sql.Contains("GRANT CREATE ON DATABASE dbdatakit TO dbdatakit_runner_main;", StringComparison.Ordinal));
        Assert.NotEqual(state.Stored[statuses[0].Container!], state.Stored[statuses[1].Container!]);

        // a host that starts again finds both logins and both passwords, and changes nothing
        var changes = state.Sql.Count(sql => sql.Contains("ALTER ROLE", StringComparison.Ordinal));
        var again = await new ServiceHost(settings, platform).StartAsync(Cancel);
        Assert.Equal(changes, state.Sql.Count(sql => sql.Contains("ALTER ROLE", StringComparison.Ordinal)));
        Assert.Single(platform.StateCreated);

        // a service whose store lost the password gets a new one, set on its login first
        var runnerPassword = state.Stored[statuses[0].Container!];
        state.Stored.Remove(statuses[0].Container!);
        await new ServiceHost(settings, platform).StartAsync(Cancel);
        Assert.NotEqual(runnerPassword, state.Stored[statuses[0].Container!]);
        Assert.Equal(HostStateServer.ScramVerifier(state.Stored[statuses[0].Container!], Convert.FromBase64String(state.Logins["dbdatakit_runner_main"].Split('$')[1].Split(':')[1])),
            state.Logins["dbdatakit_runner_main"]);
        Assert.Contains(again, s => s.Service == "runner");
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_login_the_host_could_not_make_is_made_by_the_watch()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        var state = new FakeState();
        state.Serve(platform);
        var serve = platform.ExecInput;
        var failing = true;
        platform.ExecInput = (id, command, input) => failing && command[0] != "psql" ? (1, "", "the store's key is not there yet") : serve(id, command, input);
        var log = new ListLogger();
        var host = new ServiceHost(Settings(SuiteServices.Runner) with { State = new HostStateDatabase(EngineNames.Postgres, HostStateDatabase.ContainerConnection) { Image = StateImage } }, platform, log);

        var runner = (await host.StartAsync(Cancel))[0].Container!;

        Assert.Empty(state.Stored);
        // the store took nothing, so the login was not given a password the store could not hold
        Assert.Contains(log.Entries, e => e.Message.Contains("could not write to the runner's store, so the login dbdatakit_runner_main keeps its password") && e.Message.Contains("the store's key is not there yet"));
        Assert.DoesNotContain(state.Sql, sql => sql.Contains("ALTER ROLE", StringComparison.Ordinal));
        failing = false;
        await host.CheckAsync(Cancel);
        Assert.True(state.Stored.ContainsKey(runner));
        Assert.Equal("running", (await host.StatusAsync(Cancel)).Single(s => s.Service == "state").State!.Value.ToString().ToLowerInvariant());
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_reset_gives_the_login_a_new_password_stored_from_a_container_that_runs_nothing_of_the_service_then_starts_the_service_again()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        var state = new FakeState();
        state.Serve(platform);
        var settings = Settings(SuiteServices.Runner) with { State = new HostStateDatabase(EngineNames.Postgres, HostStateDatabase.ContainerConnection) { Image = StateImage } };
        var host = new ServiceHost(settings, platform);
        var runner = (await host.StartAsync(Cancel))[0].Container!;
        var verifier = state.Logins["dbdatakit_runner_main"];
        // a password changed by hand in the store: the login no longer takes it, and the service keeps stopping at its state step
        state.Stored[runner] = "changed-by-hand";
        platform.Stop(runner);

        Assert.Null(await host.ResetStateLoginAsync(settings.Services[0], Cancel));

        var helper = platform.Created.Single(s => s.Name == "test-runner-state-reset");
        Assert.Equal(["sleep", "infinity"], helper.Entrypoint);
        Assert.Empty(helper.Networks);
        Assert.Empty(helper.Publish);
        Assert.Equal((platform.Created[0].HostFolder, platform.Created[0].Volume, platform.Created[0].Image), (helper.HostFolder, helper.Volume, helper.Image));
        Assert.Equal("none", DockerServiceContainers.Body(helper)["HostConfig"]!["NetworkMode"]!.GetValue<string>());
        Assert.Equal("sleep", DockerServiceContainers.Body(helper)["Entrypoint"]![0]!.GetValue<string>());
        // the password went to the store from the helper, its verifier to the login, and the helper is gone
        var stored = Assert.Single(state.Stored, p => p.Key != runner).Value;
        Assert.NotEqual(verifier, state.Logins["dbdatakit_runner_main"]);
        Assert.Equal(HostStateServer.ScramVerifier(stored, Convert.FromBase64String(state.Logins["dbdatakit_runner_main"].Split('$')[1].Split(':')[1])), state.Logins["dbdatakit_runner_main"]);
        Assert.Contains(platform.Removed, id => state.Stored.ContainsKey(id) && id != runner);
        Assert.Null(await platform.FindAsync("test-runner-state-reset", Cancel));
        Assert.Equal(ServiceContainerState.Running, (await platform.FindAsync(runner, Cancel))!.State);

        // a host that starts removes a helper an interrupted reset left behind, as a container of no service it runs
        var left = await platform.CreateAsync(helper, Cancel);
        await new ServiceHost(settings, platform).StartAsync(Cancel);
        Assert.Contains(left, platform.Removed);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_password_for_an_external_server_goes_through_the_running_service_or_else_a_container_of_its_image()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        var stored = new Dictionary<string, string>();
        var recovered = new Dictionary<string, bool>();
        platform.ExecInput = (id, command, input) =>
        {
            if (command is not [_, "secret", "set", HostStateServer.PasswordSecret, ..]) return (127, "", "no such command");
            stored[id] = input.TrimEnd('\n');
            recovered[id] = command.Skip(4).Contains(SecretNoun.RecoveryFlag);
            return (0, "", "");
        };
        var settings = Settings(SuiteServices.Runner) with { State = new HostStateDatabase(EngineNames.Postgres, "Host=db.example.com;Database=suite") };
        var host = new ServiceHost(settings, platform);
        var runner = (await host.StartAsync(Cancel))[0].Container!;

        // the Runner runs (it waits at its state step): the password goes into its own container
        Assert.Null(await host.StoreStatePasswordAsync(settings.Services[0], "first", Cancel));
        Assert.Equal("first", stored[runner]);
        Assert.False(recovered[runner], "the running Runner is called on its local channel");
        Assert.DoesNotContain(platform.Created, s => s.Name == "test-runner-state-reset");

        // the Runner keeps stopping at its state step: the password goes through a container of its image, and the Runner starts again
        platform.Stop(runner);
        Assert.Null(await host.StoreStatePasswordAsync(settings.Services[0], "second", Cancel));
        var helper = platform.Created.Single(s => s.Name == "test-runner-state-reset");
        Assert.Equal(["sleep", "infinity"], helper.Entrypoint);
        Assert.Contains(stored, p => p.Key != runner && p.Value == "second");
        Assert.True(recovered.Single(p => p.Key != runner).Value, "a container of the image runs no Runner, so the command opens its files with --recovery");
        Assert.Null(await platform.FindAsync("test-runner-state-reset", Cancel));
        Assert.Equal(ServiceContainerState.Running, (await platform.FindAsync(runner, Cancel))!.State);
    }

    /// <summary>An external server's logins in memory, as an administrator's login makes them: each login with the password it was given last.</summary>
    private sealed class FakeServer : IStateLogins
    {
        public Dictionary<string, string> Passwords { get; } = [];
        public string? Refuse { get; set; }

        public string Database => "suite";

        public Task<bool> ExistsAsync(string login, CancellationToken cancel) =>
            Refuse is { } refused ? throw new InvalidOperationException(refused) : Task.FromResult(Passwords.ContainsKey(login));

        public Task SetPasswordAsync(string login, string password, CancellationToken cancel)
        {
            if (Refuse is { } refused) throw new InvalidOperationException(refused);
            Passwords[login] = password;
            return Task.CompletedTask;
        }
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task On_an_external_server_the_host_makes_each_login_through_an_administrator_s_login_and_stores_its_password_in_the_service_s_store()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        var state = new FakeState();
        state.Serve(platform);
        var stored = state.Stored;
        var settings = Settings(SuiteServices.Runner, SuiteServices.Workspace) with { State = new HostStateDatabase(EngineNames.Postgres, "Host=db.example.com;Database=suite") };
        var server = new FakeServer();
        var host = new ServiceHost(settings, platform);

        // before the host service made the containers, nothing changes on the server: the password would have no store to go to
        var (step, problem) = await host.MakeStateLoginAsync(settings.Services[0], server, Cancel);
        Assert.Equal(StateLoginStep.Failed, step);
        Assert.Contains("has no container of this host yet", problem);
        Assert.Empty(server.Passwords);

        var statuses = await host.StartAsync(Cancel);
        var (runner, workspace) = (statuses[0].Container!, statuses[1].Container!);

        // each service waits at its state step: its login is made with a password of its own, which goes into its running container
        Assert.Equal((StateLoginStep.Made, (string?)null), await host.MakeStateLoginAsync(settings.Services[0], server, Cancel));
        Assert.Equal((StateLoginStep.Made, (string?)null), await host.MakeStateLoginAsync(settings.Services[1], server, Cancel));
        Assert.Equal(server.Passwords["dbdatakit_runner_main"], stored[runner]);
        Assert.Equal(server.Passwords["dbdatakit_workspace_main"], stored[workspace]);
        Assert.NotEqual(stored[runner], stored[workspace]);

        // made again, a login whose password the running service holds is kept
        var password = stored[runner];
        Assert.Equal((StateLoginStep.Kept, (string?)null), await host.MakeStateLoginAsync(settings.Services[0], server, Cancel));
        Assert.Equal(password, server.Passwords["dbdatakit_runner_main"]);

        // a login dropped on the server is made again with a new password
        server.Passwords.Remove("dbdatakit_runner_main");
        Assert.Equal(StateLoginStep.Made, (await host.MakeStateLoginAsync(settings.Services[0], server, Cancel)).Step);
        Assert.NotEqual(password, stored[runner]);
        Assert.Equal(server.Passwords["dbdatakit_runner_main"], stored[runner]);

        // a reset through the administrator's login: a new password, stored from a container of the Runner's image, and the Runner starts again
        password = stored[runner];
        Assert.Null(await host.ResetStateLoginAsync(settings.Services[0], Cancel, server));
        Assert.NotEqual(password, server.Passwords["dbdatakit_runner_main"]);
        Assert.Contains(stored, p => p.Key != runner && p.Key != workspace && p.Value == server.Passwords["dbdatakit_runner_main"]);
        Assert.Equal(ServiceContainerState.Running, (await platform.FindAsync(runner, Cancel))!.State);

        // a server that refuses the administrator says why, and the store is not changed
        server.Refuse = "The host could not sign in to the state server as dbadmin: password authentication failed";
        var before = stored[workspace];
        (step, problem) = await host.MakeStateLoginAsync(settings.Services[1], server, Cancel);
        Assert.Equal(StateLoginStep.Failed, step);
        Assert.Contains("password authentication failed", problem);
        Assert.Equal(before, stored[workspace]);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_reset_without_a_running_state_container_changes_nothing()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        var settings = Settings(SuiteServices.Runner) with { State = new HostStateDatabase(EngineNames.Postgres, HostStateDatabase.ContainerConnection) { Image = StateImage } };

        var problem = await new ServiceHost(settings, platform).ResetStateLoginAsync(settings.Services[0], Cancel);

        Assert.Contains("the state container test-state is not running", problem);
        Assert.Empty(platform.Created);
        Assert.Contains("state.image", await new ServiceHost(Settings(SuiteServices.Runner), platform).ResetStateLoginAsync(settings.Services[0], Cancel));
    }

    /// <summary>A logger that keeps what it is given.</summary>
    private sealed class ListLogger : Microsoft.Extensions.Logging.ILogger
    {
        public List<(string Message, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((formatter(state, exception), exception));
    }

    /// <summary>A container platform in memory: it keeps what it was asked to make and lets a test stop a container.</summary>
    private class FakeContainers : IServiceContainers, IContainerMemory
    {
        public long SessionBytes { get; set; }
        public Dictionary<string, long> Usage { get; } = [];
        public Task<IReadOnlyDictionary<string, long>> UsageAsync(CancellationToken cancel) => Task.FromResult<IReadOnlyDictionary<string, long>>(new Dictionary<string, long>(Usage));

        private readonly Dictionary<string, ServiceContainer> containers = [];
        protected int next;

        public string User { get; init; } = "10103:10103";
        public Dictionary<string, string> Users { get; } = [];
        public List<ServiceContainerSpec> Created { get; } = [];
        public List<string> Removed { get; } = [];
        public Dictionary<string, int> Starts { get; } = [];
        public List<(string Id, bool RequestWritten)> Started { get; } = [];
        public List<(string Id, IReadOnlyList<string> Command)> Commands { get; } = [];
        public Func<string, IReadOnlyList<string>, (int, string, string)> Exec { get; set; } = (_, _) => (127, "", "no such command");
        public Func<string, IReadOnlyList<string>, string, (int, string, string)> ExecInput { get; set; } = (_, _, _) => (127, "", "no such command");
        public List<(string Id, IReadOnlyList<string> Command, string Input)> Inputs { get; } = [];
        public List<StateContainerSpec> StateCreated { get; } = [];
        public Dictionary<string, IReadOnlyList<string>> Volumes { get; } = [];
        public Action<string>? BeforeStart { get; set; }

        /// <summary>The health every container reports; null as for an image with no health check.</summary>
        public string? Health { get; set; }

        public string Name => "fake";

        public void Add(ServiceContainer container) => containers[container.Id] = container;

        public void Stop(string id) => containers[id] = containers[id] with { State = ServiceContainerState.Exited, ExitCode = 1 };

        public Task<ServiceImage?> ImageAsync(string image, CancellationToken cancel) =>
            Task.FromResult<ServiceImage?>(new ServiceImage(image, Users.GetValueOrDefault(image, User)) { Volumes = Volumes.GetValueOrDefault(image, []) });

        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, ReadOnlyMemory<byte> input, CancellationToken cancel)
        {
            var text = System.Text.Encoding.UTF8.GetString(input.Span);
            Inputs.Add((id, command, text));
            return Task.FromResult(ExecInput(id, command, text));
        }

        public Task<string> CreateAsync(StateContainerSpec spec, CancellationToken cancel)
        {
            var id = $"c{++next}";
            StateCreated.Add(spec);
            containers[id] = new ServiceContainer(id, spec.Name, spec.Labels, ServiceContainerState.Created, null, 0);
            return Task.FromResult(id);
        }

        public Task PullAsync(string image, CancellationToken cancel) => Task.CompletedTask;

        public Task<IReadOnlyList<ServiceContainer>> ListAsync(string host, CancellationToken cancel) =>
            Task.FromResult<IReadOnlyList<ServiceContainer>>([.. containers.Values.Where(c => c.Host == host)]);

        public Task<ServiceContainer?> FindAsync(string name, CancellationToken cancel) =>
            Task.FromResult(containers.Values.FirstOrDefault(c => c.Name == name || c.Id == name) is { } found ? found with { Health = Health } : null);

        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, CancellationToken cancel)
        {
            Commands.Add((id, command));
            return Task.FromResult(Exec(id, command));
        }

        public Task<string> CreateAsync(ServiceContainerSpec spec, CancellationToken cancel)
        {
            var id = $"c{++next}";
            Created.Add(spec);
            containers[id] = new ServiceContainer(id, spec.Name, spec.Labels, ServiceContainerState.Created, null, 0);
            return Task.FromResult(id);
        }

        public Task StartAsync(string id, CancellationToken cancel)
        {
            BeforeStart?.Invoke(id);
            containers[id] = containers[id] with { State = ServiceContainerState.Running };
            Starts[id] = Starts.GetValueOrDefault(id) + 1;
            return Task.CompletedTask;
        }

        public Task StopAsync(string id, int seconds, CancellationToken cancel)
        {
            Stop(id);
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string id, CancellationToken cancel)
        {
            containers.Remove(id);
            Removed.Add(id);
            return Task.CompletedTask;
        }
    }

    // a platform that makes the gateway network's networks: each gets the next /24 of 10.99.0.0/16, its gateway the first address
    private sealed class FakeNetworkContainers : FakeContainers, IContainerNetworks
    {
        public Dictionary<string, ContainerNetworkKind> Networks { get; } = [];
        public Dictionary<string, IReadOnlyList<string>> Members { get; } = [];
        public List<EgressContainerSpec> EgressCreated { get; } = [];
        public string? Problem { get; set; }

        public Task<string?> GatewayProblemAsync(CancellationToken cancel) => Task.FromResult(Problem);

        public Task<NetworkAddress> EnsureNetworkAsync(ContainerNetworkSpec spec, CancellationToken cancel)
        {
            Networks.TryAdd(spec.Name, spec.Kind);
            Members.TryAdd(spec.Name, spec.Members);
            var n = Networks.Keys.ToList().IndexOf(spec.Name) + 1;
            return Task.FromResult(new NetworkAddress($"10.99.{n}.0/24", $"10.99.{n}.1"));
        }

        public Task<string> CreateAsync(EgressContainerSpec spec, CancellationToken cancel)
        {
            EgressCreated.Add(spec);
            var id = $"c{++next}";
            Add(new ServiceContainer(id, spec.Name, spec.Labels, ServiceContainerState.Created, null, 0));
            return Task.FromResult(id);
        }
    }

    private HostSettings Gateway(params HostedService[] services) =>
        new("/var/run/docker.sock", root, services) { Prefix = "test", WatchSeconds = 5, Network = HostNetwork.Gateway, Egress = Image.Replace('1', '9') };

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task With_the_gateway_network_on_a_platform_that_cannot_make_it_the_host_starts_no_service()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();

        var statuses = await new ServiceHost(Gateway(new HostedService(SuiteServices.Runner, Image, [])), platform).StartAsync(Cancel);

        Assert.Equal("the networks of the gateway network could not be made: the container platform fake cannot carry the gateway network.", Assert.Single(statuses).Problem);
        Assert.Empty(platform.Created);

        var refusing = new FakeNetworkContainers { User = TestAccount.User(root), Problem = "the Podman Engine cannot carry it" };
        statuses = await new ServiceHost(Gateway(new HostedService(SuiteServices.Runner, Image, [])), refusing).StartAsync(Cancel);
        Assert.Contains("the Podman Engine cannot carry it", Assert.Single(statuses).Problem);
        Assert.Empty(refusing.Created);
        Assert.Empty(refusing.Networks);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task With_the_gateway_network_each_service_sits_on_its_own_network_asks_the_sidecar_for_names_and_publishes_through_it()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = new FakeNetworkContainers { User = TestAccount.User(root), ExecInput = (_, _, _) => (0, "", "") };
        var settings = Gateway(new HostedService(SuiteServices.Console, Image, [7800]), new HostedService(SuiteServices.Runner, Image, []));
        // the runner's list as the console last gave it, kept by the host
        EgressLists.Load(settings.Folders).Set("runner",
            ["https://api.example.com", "https://login.example.com", "tcp://*.example.com:5432", "tcp://10.1.2.3:1433", "tcp://host.internal:1433", "tcp://db.internal:5432"]);

        var statuses = await new ServiceHost(settings, platform).StartAsync(Cancel);

        Assert.All(statuses, s => Assert.Null(s.Problem));
        Assert.Equal(ContainerNetworkKind.Outside, platform.Networks["test-egress"]);
        Assert.Equal(ContainerNetworkKind.Egress, platform.Networks["test-egress-runner"]);
        Assert.Equal(ContainerNetworkKind.Internal, platform.Networks["test-internal-console-runner"]);
        // each network names its members in a fixed order, the order a platform without DNS servers on them gives their addresses by
        Assert.Empty(platform.Members["test-egress"]);
        Assert.Equal([GatewayNetwork.Service, "runner"], platform.Members["test-egress-runner"]);
        Assert.Equal(["console", "runner"], platform.Members["test-internal-console-runner"]);
        var runner = platform.Created.Single(c => c.Service == "runner");
        Assert.Equal(["test-egress-runner", "test-internal-console-runner"], runner.Networks);
        Assert.Equal(["10.99.4.1"], runner.Dns);
        // the console publishes nothing itself: the sidecar publishes its port and hands each connection on to it
        Assert.Empty(platform.Created.Single(c => c.Service == "console").Publish);
        var egress = Assert.Single(platform.EgressCreated);
        Assert.Equal([7800], egress.Publish);
        Assert.Equal(["svc-console", "svc-runner"], egress.Services.Select(s => s.Interface));
        Assert.Equal("02:dd:0a:63:04:01", egress.Services[1].MacAddress);

        // the sidecar is given its settings once the services run, one item a line; the names under an exact name stay unknown, unless a wildcard
        // allows them
        var (_, command, input) = Assert.Single(platform.Inputs);
        Assert.Equal(GatewayNetwork.ApplyCommand, command);
        Assert.Equal("""
            version 1
            outside outside 10.99.1.1
            host-name host.internal
            service console svc-console 10.99.2.1/24
            service runner svc-runner 10.99.4.1/24
            publish console 7800
            allow runner api.example.com 443
            allow runner login.example.com 443
            allow runner *.example.com 5432
            allow-address runner 10.1.2.3 1433
            host runner 1433
            allow runner db.internal 5432
            below runner db.internal

            """.Replace("\r\n", "\n"), input);
    }

    /// <summary>
    /// The console gives a service's list through the host API's call <c>outbound</c>: the host keeps it, gives the running sidecar its settings again at
    /// once, and still has it at its next start. Only the console's container may make the call, an entry the sidecar cannot apply is refused, and a
    /// list that allows every destination lets the service reach nothing through the sidecar, which the answer says.
    /// </summary>
    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_list_the_console_gives_reaches_the_running_sidecar_at_once_and_is_kept()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = new FakeNetworkContainers { User = TestAccount.User(root), ExecInput = (_, _, _) => (0, "", "") };
        var settings = Gateway(new HostedService(SuiteServices.Console, Image, [7800]), new HostedService(SuiteServices.Runner, Image, []));
        var host = new ServiceHost(settings, platform);
        Assert.All(await host.StartAsync(Cancel), s => Assert.Null(s.Problem));
        Assert.DoesNotContain("allow runner", platform.Inputs.Last().Input);

        var answer = await host.OutboundAsync(new System.Text.Json.Nodes.JsonObject { ["service"] = "runner", ["entries"] = new System.Text.Json.Nodes.JsonArray("https://api.example.com") }, Cancel);
        Assert.True((bool)answer["outbound"]!["applied"]!);
        Assert.Contains("allow runner api.example.com 443", platform.Inputs.Last().Input);
        Assert.Equal(["https://api.example.com"], new ServiceHost(settings, platform).Lists.Given("runner").Entries);

        // the same list again changes nothing; an IPv6 address and an unknown service are refused, and the list stays
        var count = platform.Inputs.Count;
        Assert.False((bool)(await host.OutboundAsync(new System.Text.Json.Nodes.JsonObject { ["service"] = "runner", ["entries"] = new System.Text.Json.Nodes.JsonArray("https://api.example.com") }, Cancel))["outbound"]!["changed"]!);
        Assert.Equal(count, platform.Inputs.Count);
        Assert.Contains("IPv6", (string)(await host.OutboundAsync(new System.Text.Json.Nodes.JsonObject { ["service"] = "runner", ["entries"] = new System.Text.Json.Nodes.JsonArray("tcp://[2001:db8::1]:5432") }, Cancel))["error"]!);
        Assert.NotNull((await host.OutboundAsync(new System.Text.Json.Nodes.JsonObject { ["service"] = "printer", ["entries"] = null }, Cancel))["error"]);
        Assert.Equal(["https://api.example.com"], host.Lists.Given("runner").Entries);

        // a list that allows every destination: the sidecar forwards nothing for the service, and the answer says so
        var open = await host.OutboundAsync(new System.Text.Json.Nodes.JsonObject { ["service"] = "runner", ["entries"] = null }, Cancel);
        Assert.Contains("reaches nothing outside", (string)open["outbound"]!["note"]!);
        Assert.DoesNotContain("allow runner", platform.Inputs.Last().Input);

        // only the console's container may give a list
        var call = HostApiCalls.Find("outbound")!;
        Assert.True(call.MayAsk("console"));
        Assert.False(call.MayAsk("runner"));
        Assert.Contains("only the console's may", call.Refusal("runner"));
    }

    /// <summary>
    /// The console gives the host its own list and the Gateway's as it gives the Runner's: the sidecar is given each at once, so on the gateway network the console and the
    /// Gateway reach only what their lists name.
    /// </summary>
    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task The_console_gives_its_own_list_and_the_Gateways_and_the_sidecar_applies_each()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = new FakeNetworkContainers { User = TestAccount.User(root), ExecInput = (_, _, _) => (0, "", "") };
        var settings = Gateway(new HostedService(SuiteServices.Console, Image, [7800]), new HostedService(SuiteServices.Gateway, Image, [7820]));
        var host = new ServiceHost(settings, platform);
        Assert.All(await host.StartAsync(Cancel), s => Assert.Null(s.Problem));

        var console = await host.OutboundAsync(new System.Text.Json.Nodes.JsonObject { ["service"] = "console", ["entries"] = new System.Text.Json.Nodes.JsonArray("https://api.openai.com", "tcp://far.example.com:7840") }, Cancel);
        Assert.True((bool)console["outbound"]!["applied"]!, console.ToJsonString());
        var gateway = await host.OutboundAsync(new System.Text.Json.Nodes.JsonObject { ["service"] = "gateway", ["entries"] = new System.Text.Json.Nodes.JsonArray("https://login.example.com") }, Cancel);
        Assert.True((bool)gateway["outbound"]!["applied"]!, gateway.ToJsonString());

        var input = platform.Inputs.Last().Input;
        Assert.Contains("allow console api.openai.com 443", input);
        Assert.Contains("allow console far.example.com 7840", input);
        Assert.Contains("allow gateway login.example.com 443", input);
        Assert.DoesNotContain("allow gateway api.openai.com", input);
        Assert.Equal(["https://login.example.com"], new ServiceHost(settings, platform).Lists.Given("gateway").Entries);
    }
}
