using System.Security.Principal;
using DbDataKit.Sandbox;
using DbDataKit.Sandbox.Wslc;

/// <summary>
/// The sandbox launcher itself on wslc, checked the way a service calls it: <c>launcher</c> serves a named pipe of its own as the job's account and
/// sends runs through <see cref="SandboxClient"/>; <c>client</c> sends the same runs to the launcher installed as the Windows service
/// <c>DbDataSandbox</c>. The runtime <c>dotnet</c> is our runtime image (dist/images/Dockerfile.runtime), given as a saved image file.
/// </summary>
static class LauncherProbe
{
    // Each line is "name=value". bash's /dev/tcp makes the connections: the runtime image has no wget or curl.
    const string Script = """
        echo "uid=$(id -u)"
        echo "net=$(ls /sys/class/net | tr '\n' ' ')"
        echo "outbound=$(timeout 5 bash -c 'echo > /dev/tcp/1.1.1.1/80' 2>&1 && echo connected)"
        echo "loopback=$(timeout 5 bash -c 'echo > /dev/tcp/127.0.0.1/1' 2>&1 && echo connected)"
        for f in CapEff CapBnd CapPrm Seccomp; do echo "$f=$(grep "^$f:" /proc/self/status | cut -f2)"; done
        echo "write_work=$( (echo done > /work/out.txt) 2>&1 && echo wrote)"
        echo "read_input=$(cat /input/pkg/in.txt 2>&1)"
        echo "write_input=$( (echo x > /input/pkg/x.txt) 2>&1 && echo wrote)"
        echo "secret=$(grep -rsl 'do not read' / --exclude-dir=proc --exclude-dir=sys 2>/dev/null | head -3 | tr '\n' ' ')"
        echo "mount=$(mount -t tmpfs none /tmp 2>&1 && echo allowed)"
        echo "proxy=${HTTP_PROXY}${HTTPS_PROXY}${http_proxy}${https_proxy}"
        while read -r src dst fs opts rest; do case "$fs" in 9p|drvfs|virtiofs|fuse|cifs) echo "windows=$dst";; esac; done < /proc/mounts
        """;

    /// <summary>Starts a launcher on its own pipe and session as this account, then sends it the runs.</summary>
    public static async Task<bool> LauncherAsync(string root, string image, string imageFile)
    {
        var report = new Report(Path.Combine(root, "out", "launcher-" + Environment.UserName + ".txt"));
        var folder = Path.Combine(root, "launcher");
        WslcContainers? platform = null;
        try
        {
            var me = WindowsIdentity.GetCurrent().User!.Value;
            var settings = new SandboxLauncherSettings(folder, new Dictionary<string, string>
            {
                ["dotnet"] = image,
                ["root"] = "mcr.microsoft.com/dotnet/runtime-deps:10.0-alpine",
            })
            { ServedSids = new HashSet<string> { me } };
            platform = new WslcContainers(new SandboxSessionSettings("dbdatakit-launcher-probe", Path.Combine(root, "launcher-session"), 2048, 2), settings);
            platform.StartSession();
            if (!await platform.ImageExistsAsync(image, CancellationToken.None)) await platform.LoadImageAsync(imageFile, CancellationToken.None);
            var launcher = new SandboxLauncher(settings, platform);
            await launcher.PrepareAsync(CancellationToken.None);
            report.Add("prepared", "the probe run passed");
            Directory.CreateDirectory(Path.Combine(folder, "shared", "pkg"));
            File.WriteAllText(Path.Combine(folder, "shared", "pkg", "in.txt"), "shared file");
            File.WriteAllText(Path.Combine(folder, "secret.txt"), "do not read");
            using var stop = new CancellationTokenSource();
            var pipe = "dbdatakit-sandbox-probe";
            var serving = SandboxPipe.ServeAsync(launcher, pipe, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, stop.Token);
            await ClientChecksAsync(new SandboxClient(SandboxClient.PipePrefix + pipe, folder), report, rootImage: true);
            await stop.CancelAsync();
            await serving;
        }
        catch (Exception e)
        {
            report.Fail($"error 0x{e.HResult:X8} {e.GetType().Name}: {e.Message}");
            report.Add("exception", e.ToString().ReplaceLineEndings(" | "));
        }
        finally
        {
            if (platform is not null) await EndAsync(platform, report);
        }
        return report.Finish();
    }

    // How long the launcher's session may take to end; it ends in under a second when wslc answers.
    static readonly TimeSpan EndLimit = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Ends the launcher's session on a thread of its own. Its <c>Terminate</c> sometimes does not return on the hosted runner: that is recorded
    /// as what wslc did, the session is left running and the probe ends, instead of the probe waiting on it until the job's limit.
    /// </summary>
    static async Task EndAsync(WslcContainers platform, Report report)
    {
        report.Add("step", "end the launcher's session");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var ending = Task.Run(platform.Dispose);
        if (await Task.WhenAny(ending, Task.Delay(EndLimit)) != ending)
        {
            report.Add("session ended", $"no: it did not end within {EndLimit.TotalSeconds:F0} s, and the session is left running");
            return;
        }
        try
        {
            await ending;
            report.Add("session ended ms", watch.ElapsedMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (Exception e)
        {
            report.Fail($"the launcher's session ended with an error 0x{e.HResult:X8} {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>Sends the runs to the launcher installed as the Windows service, whose folder is <paramref name="folder"/>.</summary>
    public static async Task<bool> ClientAsync(string root, string folder)
    {
        var report = new Report(Path.Combine(root, "out", "client-" + Environment.UserName + ".txt"));
        try
        {
            await ClientChecksAsync(new SandboxClient(SandboxClient.PipePrefix + "dbdatakit-sandbox", folder), report, rootImage: false);
        }
        catch (Exception e)
        {
            report.Fail($"error 0x{e.HResult:X8} {e.GetType().Name}: {e.Message}");
            report.Add("exception", e.ToString().ReplaceLineEndings(" | "));
        }
        return report.Finish();
    }

    static async Task ClientChecksAsync(SandboxClient client, Report report, bool rootImage)
    {
        var cancel = CancellationToken.None;
        var limits = await client.LimitsAsync(cancel);
        report.Add("limits", $"{limits.MemoryMb} MB, {limits.Cpus} CPUs, {limits.TimeoutSeconds} s");
        // the shared folder is filled by the launcher's own account in the launcher mode; through the service, the caller shares it
        if (!rootImage)
        {
            await using var share = await client.CreateShareAsync("pkg", cancel);
            File.WriteAllText(Path.Combine(share.Folder, "in.txt"), "shared file");
            await share.SealAsync(cancel);
        }

        var values = new Dictionary<string, string>();
        var windows = new List<string>();
        await using (var run = await client.CreateRunAsync(new SandboxRequest("isolation", "dotnet", ["bash", "-c", Script], ["pkg"], null, 256, 1, 64, 120), cancel))
        {
            var result = await run.StartAsync(cancel);
            report.Add("isolation exit", $"{result.ExitCode} {result.Failure ?? result.Refused ?? ""}");
            foreach (var line in result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                report.Add("container", line);
                var equals = line.IndexOf('=');
                if (equals < 0) continue;
                if (line[..equals] == "windows") windows.Add(line[(equals + 1)..]);
                else values[line[..equals]] = line[(equals + 1)..];
            }
            report.Check("the run's output is in its folder", File.Exists(Path.Combine(run.Folder, "out.txt")), run.Folder);
        }
        string Value(string name) => values.TryGetValue(name, out var value) ? value : "(not printed)";
        report.Check("runs as the image's unprivileged account", Value("uid") == "65534", Value("uid"));
        report.Check("only a loopback", Value("net") == "lo", Value("net"));
        report.Check("no connection out", !Value("outbound").EndsWith("connected", StringComparison.Ordinal), Value("outbound"));
        report.Check("no connection to the loopback", !Value("loopback").EndsWith("connected", StringComparison.Ordinal), Value("loopback"));
        report.Check("no capabilities", Value("CapEff") == "0000000000000000" && Value("CapBnd") == "0000000000000000" && Value("CapPrm") == "0000000000000000",
            $"CapEff {Value("CapEff")}, CapBnd {Value("CapBnd")}, CapPrm {Value("CapPrm")}");
        report.Check("writes its own folder", Value("write_work") == "wrote", Value("write_work"));
        report.Check("reads its read-only folder", Value("read_input") == "shared file", Value("read_input"));
        report.Check("cannot write its read-only folder", Value("write_input") != "wrote", Value("write_input"));
        report.Check("finds no file from outside its folders", Value("secret") == "", Value("secret"));
        report.Check("cannot mount", !Value("mount").EndsWith("allowed", StringComparison.Ordinal), Value("mount"));
        report.Check("no proxy of the machine", Value("proxy") == "", Value("proxy"));
        report.Check("no other Windows folder", windows.All(w => w is "/work" || w.StartsWith("/input/", StringComparison.Ordinal)), string.Join(" ", windows));

        var started = DateTime.UtcNow;
        var slow = await client.RunAsync(new SandboxRequest("slow", "dotnet", ["sleep", "600"], null, null, 64, 1, 16, 3), cancel);
        var took = DateTime.UtcNow - started;
        report.Check("stopped at its time limit", slow.TimedOut && took < TimeSpan.FromSeconds(30), $"timed out {slow.TimedOut}, exit {slow.ExitCode}, {took.TotalMilliseconds:F0} ms");

        if (rootImage)
        {
            var root = await client.RunAsync(new SandboxRequest("root", "root", ["true"], null, null, 64, 1, 16, 30), cancel);
            report.Check("an image that runs as root is refused", (root.Failure ?? "").Contains("runs as root", StringComparison.Ordinal), root.Failure ?? $"exit {root.ExitCode}");
        }
    }
}
