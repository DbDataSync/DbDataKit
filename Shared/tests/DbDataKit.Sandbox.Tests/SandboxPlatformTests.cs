using System.Collections.Concurrent;
using System.Security.AccessControl;
using System.Security.Principal;

namespace DbDataKit.Sandbox.Tests;

/// <summary>
/// What the launcher does on any container platform: the container it asks for, the time limit it keeps, what it removes at its start, and on
/// Windows its named pipe, the callers it serves and the access lists of its folders. A fake platform stands in for Docker and wslc, so these run
/// on Linux and Windows alike.
/// </summary>
public sealed class SandboxPlatformTests : IDisposable
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly string root = Directory.CreateTempSubdirectory("sandbox-platform-").FullName;

    public void Dispose() => SandboxFolders.Delete(root, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

    private SandboxLauncherSettings Settings() => new(root, new Dictionary<string, string> { ["dotnet"] = "registry.example/sandbox-dotnet@sha256:0a0e" })
    {
        ProbeTimeoutSeconds = 5,
    };

    private static string Request(string run, IReadOnlyList<string> command, int timeoutSeconds = 30, IReadOnlyList<string>? readOnly = null) =>
        new SandboxRequest(run, "dotnet", command, readOnly, new Dictionary<string, string> { ["ORDER"] = "42" }, 256, 1, 64, timeoutSeconds).ToJson();

    [Fact]
    public async Task The_launcher_asks_the_platform_for_the_request_s_container_in_a_folder_of_its_own()
    {
        var platform = new FakeContainers();
        var launcher = new SandboxLauncher(Settings(), platform);
        SandboxFolders.Prepare(launcher.Settings);
        Directory.CreateDirectory(Path.Combine(root, "shared", "packages", "orders"));

        var (run, answer) = await launcher.OpenAsync(Request("orders-42", ["write", "out.txt", "done"], readOnly: ["packages/orders"]), SandboxCaller.Self(), Cancel);
        Assert.Null(answer);
        string folder;
        await using (run)
        {
            folder = run!.Folder;
            var result = await run.StartAsync(Cancel);
            Assert.Equal(0, result.ExitCode);
            Assert.Equal("done", File.ReadAllText(Path.Combine(folder, "out.txt")));
        }

        var container = Assert.Single(platform.Created);
        Assert.Equal("registry.example/sandbox-dotnet@sha256:0a0e", container.Image);
        Assert.Equal(["packages/orders"], container.Request.ReadOnly);
        Assert.Equal(folder, container.Folder);
        Assert.Equal(Path.GetFileName(folder), container.RunId);
        Assert.Contains(platform.Removed, id => id == platform.Ids[0]);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void The_path_a_folder_is_shared_under_follows_from_its_files_paths_and_hashes_alone()
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "package")).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "lib"));
        File.WriteAllText(Path.Combine(folder, "job.dll"), "the job");
        File.WriteAllText(Path.Combine(folder, "lib", "native.so"), "native");
        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(f => (Path.GetRelativePath(folder, f), Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))));

        Assert.Equal("runner/packages/" + SandboxFolderShares.FolderHash(folder), SandboxFolderShares.PathOf("runner/packages", files));
    }

    [Fact]
    public async Task A_shared_folder_is_removed_only_by_the_account_that_shared_it_and_not_while_a_run_reads_it()
    {
        var platform = new FakeContainers();
        var launcher = new SandboxLauncher(Settings(), platform);
        SandboxFolders.Prepare(launcher.Settings);
        var owner = SandboxCaller.Self();
        var (_, staging, refusal) = SandboxShare.Open(launcher.Settings, "packages/orders/2.0", owner);
        Assert.Null(refusal);
        File.WriteAllText(Path.Combine(staging!, "job.txt"), "version 2");
        Assert.Null(SandboxShare.Seal(launcher.Settings, staging!, "packages/orders/2.0", owner, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance));
        SandboxFolders.Delete(staging!, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        var shared = Path.Combine(root, "shared", "packages", "orders", "2.0");

        // another account the launcher serves may not remove it
        var other = new SandboxCaller(4242, owner.Gid, owner.Sid is null ? null : "S-1-5-21-1-2-3-4242");
        var (none, refused) = launcher.Unshare("packages/orders/2.0", other);
        Assert.Null(none);
        Assert.Equal("The folder 'packages/orders/2.0' was shared by another account; only that account removes it.", refused);
        Assert.True(Directory.Exists(shared));

        // nor its own account while a run reads it, or a folder under it
        var (run, answer) = await launcher.OpenAsync(Request("orders-7", ["exit", "0"], readOnly: ["packages/orders/2.0"]), SandboxCaller.Self(), Cancel);
        Assert.Null(answer);
        await using (run)
        {
            var (busy, _) = launcher.Unshare("packages/orders/2.0", owner);
            Assert.Equal(new SandboxUnshareAnswer(SandboxUnshare.InUse, "The run orders-7 reads the folder 'packages/orders/2.0'; it is removed once no run reads it, so ask again after the run ends."), busy);
            Assert.True(Directory.Exists(shared));
        }

        // once the run is closed it goes, and a run that names it then is refused
        var (removed, _) = launcher.Unshare("packages/orders/2.0", owner);
        Assert.Equal(SandboxUnshare.Removed, removed!.Outcome);
        Assert.False(Directory.Exists(shared));
        Assert.Null(SandboxShare.Owner(launcher.Settings, "packages/orders/2.0"));
        Assert.Equal(SandboxUnshare.NotShared, launcher.Unshare("packages/orders/2.0", owner).Answer!.Outcome);
        var (late, lateAnswer) = await launcher.OpenAsync(Request("orders-8", ["exit", "0"], readOnly: ["packages/orders/2.0"]), SandboxCaller.Self(), Cancel);
        Assert.Null(late);
        Assert.Contains("packages/orders/2.0", lateAnswer!.Refused ?? lateAnswer.Failure, StringComparison.Ordinal);

        // a folder nobody recorded (shared by hand) is removed by no account
        Directory.CreateDirectory(Path.Combine(root, "shared", "by-hand"));
        Assert.StartsWith("The launcher has no record of the account that shared the folder 'by-hand'", launcher.Unshare("by-hand", owner).Refusal, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_past_its_time_limit_is_stopped_by_the_launcher_and_its_container_removed()
    {
        var platform = new FakeContainers();
        var launcher = new SandboxLauncher(Settings(), platform);
        SandboxFolders.Prepare(launcher.Settings);

        var started = DateTime.UtcNow;
        var result = await launcher.RunAsync(Request("slow", ["hang"], timeoutSeconds: 1), Cancel);

        Assert.True(result.TimedOut);
        Assert.Equal(137, result.ExitCode);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(20));
        Assert.Equal(platform.Ids, platform.Killed);
        Assert.Equal(platform.Ids, platform.Removed.Distinct());
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(root, "runs")));
    }

    [Fact]
    public async Task At_its_start_the_launcher_removes_what_an_earlier_launcher_left_and_runs_its_probe()
    {
        var platform = new FakeContainers();
        var launcher = new SandboxLauncher(Settings() with { ProbeCommand = ["exit", "0"] }, platform);
        Directory.CreateDirectory(Path.Combine(root, "runs", "5f2a"));

        await launcher.PrepareAsync(Cancel);

        Assert.Equal(["5f2a"], platform.Leftovers);
        Assert.False(Directory.Exists(Path.Combine(root, "runs", "5f2a")));
        Assert.Equal("probe", Assert.Single(platform.Created).Request.Run);
    }

    [Fact]
    public async Task A_probe_that_fails_stops_the_start_naming_the_platform_and_the_image()
    {
        var launcher = new SandboxLauncher(Settings() with { ProbeCommand = ["exit", "3"] }, new FakeContainers());

        var e = await Assert.ThrowsAsync<SandboxLauncherStartException>(() => launcher.PrepareAsync(Cancel));

        Assert.StartsWith("The sandbox launcher's probe run on the container runtime 'fake' with the image registry.example/sandbox-dotnet@sha256:0a0e failed (exit 3)", e.Message);
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task On_windows_a_served_caller_runs_through_the_named_pipe_in_a_folder_only_it_and_the_launcher_reach()
    {
        // xunit runs every test on every system; this one skips where it cannot run
        if (!OperatingSystem.IsWindows()) Assert.Skip("the named pipe is Windows' only");
        var me = WindowsIdentity.GetCurrent().User!.Value;
        var platform = new FakeContainers { OnStart = c => startAccounts.Add(AccountsOf(c.Folder)) };
        var launcher = new SandboxLauncher(Settings() with { ServedSids = new HashSet<string> { me } }, platform);
        SandboxFolders.Prepare(launcher.Settings);
        var pipe = "dbdatakit-sandbox-test-" + Guid.NewGuid().ToString("N")[..8];
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var serving = SandboxPipe.ServeAsync(launcher, pipe, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, stop.Token);
        var client = new SandboxClient(SandboxClient.PipePrefix + pipe, root);

        var limits = await client.LimitsAsync(Cancel);
        Assert.Equal(launcher.Settings.MaxMemoryMb, limits.MemoryMb);

        await using (var share = await client.CreateShareAsync("packages/orders/1.4.0", Cancel))
        {
            File.WriteAllText(Path.Combine(share.Folder, "job.dll"), "job");
            await share.SealAsync(Cancel);
        }
        Assert.Equal("job", File.ReadAllText(Path.Combine(root, "shared", "packages", "orders", "1.4.0", "job.dll")));

        await using (var run = await client.CreateRunAsync(new SandboxRequest("orders-42", "dotnet", ["write", "out.txt", "done"], ["packages/orders/1.4.0"], null, 256, 1, 64, 30), Cancel))
        {
            File.WriteAllText(Path.Combine(run.Folder, "in.txt"), "input");
            var result = await run.StartAsync(Cancel);
            Assert.Equal(0, result.ExitCode);
            Assert.Equal("done", File.ReadAllText(Path.Combine(run.Folder, "out.txt")));
        }

        var accounts = Assert.Single(startAccounts);
        Assert.Contains(me, accounts);
        Assert.Contains(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Value, accounts);
        Assert.Contains(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null).Value, accounts);
        Assert.Equal(3, accounts.Count);
        Assert.Equal(me, Assert.Single(platform.Created).Caller.Sid);
        await stop.CancelAsync();
        await serving;
    }

    private readonly ConcurrentBag<HashSet<string>> startAccounts = [];

    [Fact]
    public async Task On_windows_a_caller_the_launcher_does_not_serve_is_refused_naming_its_account()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("the named pipe is Windows' only");
            return;
        }
        var platform = new FakeContainers();
        var launcher = new SandboxLauncher(Settings() with { ServedSids = new HashSet<string> { "S-1-5-80-1-2-3-4-5" } }, platform);
        SandboxFolders.Prepare(launcher.Settings);
        var pipe = "dbdatakit-sandbox-test-" + Guid.NewGuid().ToString("N")[..8];
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var serving = SandboxPipe.ServeAsync(launcher, pipe, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, stop.Token);
        var client = new SandboxClient(SandboxClient.PipePrefix + pipe, root);

        var e = await Assert.ThrowsAsync<SandboxRefusedException>(() => client.CreateRunAsync(new SandboxRequest("r", "dotnet", ["exit", "0"], null, null, 64, 1, 4, 10), Cancel));

        Assert.Equal($"The launcher does not serve the account {WindowsIdentity.GetCurrent().User!.Value}; it serves S-1-5-80-1-2-3-4-5.", e.Message);
        Assert.Empty(platform.Created);
        await stop.CancelAsync();
        await serving;
    }

    [Fact]
    public async Task A_client_with_no_launcher_on_its_pipe_says_none_answers()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("the named pipe is Windows' only");
            return;
        }
        var client = new SandboxClient(SandboxClient.PipePrefix + "dbdatakit-sandbox-nobody", root) { PipeConnectTimeout = TimeSpan.FromMilliseconds(200) };

        var e = await Assert.ThrowsAsync<SandboxUnavailableException>(() => client.LimitsAsync(Cancel));

        Assert.StartsWith(@"No sandbox launcher answers on \\.\pipe\dbdatakit-sandbox-nobody", e.Message);
    }

    // the accounts the folder's access list names, read when the run starts
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static HashSet<string> AccountsOf(string folder)
    {
        var rules = new DirectoryInfo(folder).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier));
        return rules.Cast<FileSystemAccessRule>().Select(r => r.IdentityReference.Value).ToHashSet();
    }
}

/// <summary>
/// A container platform for tests. A command is one of <c>exit &lt;code&gt;</c>, <c>write &lt;file&gt; &lt;text&gt;</c> (writes the file into the
/// run's folder and exits 0) and <c>hang</c> (runs until it is killed).
/// </summary>
internal sealed class FakeContainers : ISandboxContainers
{
    private readonly ConcurrentDictionary<string, (SandboxContainer Container, TaskCompletionSource<int> Exit)> containers = new();

    public List<SandboxContainer> Created { get; } = [];

    public List<string> Ids { get; } = [];

    public List<string> Killed { get; } = [];

    public List<string> Removed { get; } = [];

    public IReadOnlyCollection<string>? Leftovers { get; private set; }

    public Action<SandboxContainer>? OnStart { get; init; }

    public string Name => "fake";

    public Task<bool> ImageExistsAsync(string image, CancellationToken cancel) => Task.FromResult(true);

    public Task PullAsync(string image, CancellationToken cancel) => Task.CompletedTask;

    public Task<string> CreateAsync(SandboxContainer container, CancellationToken cancel)
    {
        var id = "c" + Guid.NewGuid().ToString("N")[..8];
        lock (Created)
        {
            Created.Add(container);
            Ids.Add(id);
        }
        containers[id] = (container, new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously));
        return Task.FromResult(id);
    }

    public Task StartAsync(string id, CancellationToken cancel)
    {
        var (container, exit) = containers[id];
        OnStart?.Invoke(container);
        var command = container.Request.Command;
        switch (command[0])
        {
            case "exit":
                exit.TrySetResult(int.Parse(command[1], System.Globalization.CultureInfo.InvariantCulture));
                break;
            case "write":
                File.WriteAllText(Path.Combine(container.Folder, command[1]), command[2]);
                exit.TrySetResult(0);
                break;
        }
        return Task.CompletedTask;
    }

    public Task<int> WaitAsync(string id, CancellationToken cancel) => containers[id].Exit.Task.WaitAsync(cancel);

    public Task KillAsync(string id, CancellationToken cancel)
    {
        lock (Killed) Killed.Add(id);
        containers[id].Exit.TrySetResult(137);
        return Task.CompletedTask;
    }

    public Task<(string Stdout, string Stderr, bool Truncated)> LogsAsync(string id, int maxBytes, CancellationToken cancel) => Task.FromResult(("", "", false));

    public Task RemoveAsync(string id, CancellationToken cancel)
    {
        lock (Removed) Removed.Add(id);
        if (containers.TryGetValue(id, out var c)) c.Exit.TrySetResult(137);
        return Task.CompletedTask;
    }

    public Task RemoveLeftoversAsync(IReadOnlyCollection<string> runIds, CancellationToken cancel)
    {
        Leftovers = runIds;
        return Task.CompletedTask;
    }
}
