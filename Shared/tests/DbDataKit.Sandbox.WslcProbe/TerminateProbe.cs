using System.Diagnostics;
using System.Text.Json;
using Microsoft.WSL.Containers;

/// <summary>
/// One start and end of a wslc session, for the stop probe (wslc-terminate.ps1): starts a session of its own name and storage folder, runs
/// what the variant asks, and ends it with <c>Terminate</c>, bounded. It writes what it saw as one JSON object to <c>&lt;root&gt;\out\terminate-&lt;n&gt;.json</c>,
/// with the host compute service's systems that appeared when the session started, so a script can end the session's machine when Terminate
/// does not return. Exit code 0 when Terminate returned, 3 when it did not, 1 on another failure. Variants:
///   idle: a container runs and exits, then Terminate;
///   running: a container is still running at Terminate;
///   stopped-first: a container is started, stopped and deleted, then Terminate;
///   guest-poweroff: a privileged container powers the session's VM off (sysrq o), then Terminate;
///   plan9-nat: as idle, with wslc's settings.yaml asking for Plan 9 file shares and NAT networking (wslc-terminate.ps1 writes it), which
///   keeps WSL's device host (wsldevicehost.dll, in a dllhost.exe) from loading for the wslc command;
///   shares: twenty containers as the sandbox launcher runs them, each with a folder of the host writable at /work and one read-only at
///   /shared, writing and reading a file of 8 MB in them, with no network;
///   shares-bridged: the same, on wslc's bridged network, each container also fetching a page;
///   long: the shares workload for eight minutes, a container every few seconds, as a launcher's session lives through many runs.
/// Each cycle records whether a dllhost.exe holds wsldevicehost.dll while the session runs.
/// </summary>
static class TerminateProbe
{
    const string Image = "mcr.microsoft.com/dotnet/runtime-deps:10.0-alpine";
    static readonly TimeSpan Call = TimeSpan.FromSeconds(60);

    public static async Task<int> RunAsync(string root, string variant, int number)
    {
        var result = new Dictionary<string, object?> { ["number"] = number, ["variant"] = variant };
        var file = Path.Combine(root, "out", $"terminate-{number}.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        void Save() => File.WriteAllText(file, JsonSerializer.Serialize(result));
        var name = $"dbdatakit-stop-{number}";
        var storage = Path.Combine(root, $"store-{number}");
        result["session"] = name;
        result["storage"] = storage;
        Directory.CreateDirectory(storage);
        try
        {
            var before = ComputeSystems();
            var session = new Session(new SessionSettings(name, storage));
            await Bounded("start", () => session.Start());
            result["computeSystems"] = ComputeSystems().Except(before).ToList();
            Save();
            await Bounded("pull", () => session.PullImageAsync(new PullImageOptions(Image)).AsTask(), TimeSpan.FromSeconds(180));
            Container? left = null;
            switch (variant)
            {
                case "idle":
                case "plan9-nat":
                    await Bounded("container", () => RunToEnd(session, new ContainerSettings(Image) { InitProcess = Process("true") }));
                    break;
                case "shares":
                case "shares-bridged":
                case "long":
                    var work = Path.Combine(root, $"work-{number}");
                    var shared = Path.Combine(root, $"shared-{number}");
                    Directory.CreateDirectory(work);
                    Directory.CreateDirectory(shared);
                    File.WriteAllBytes(Path.Combine(shared, "in.bin"), new byte[8 << 20]);
                    var fetch = variant == "shares-bridged" ? "; wget -T 5 -q -O /dev/null http://mcr.microsoft.com/ ; echo fetched $?" : "";
                    var until = DateTime.UtcNow + TimeSpan.FromMinutes(8);
                    for (var i = 0; variant == "long" ? DateTime.UtcNow < until : i < 20; i++)
                    {
                        var settings = new ContainerSettings(Image)
                        {
                            InitProcess = Process("sh", "-c", $"cat /shared/in.bin > /work/out-{i}.bin && md5sum /work/out-{i}.bin{fetch}"),
                            Volumes = new List<ContainerVolume> { new(work, "/work", false), new(shared, "/shared", true) },
                            NetworkingMode = variant == "shares-bridged" ? ContainerNetworkingMode.Bridged : ContainerNetworkingMode.None,
                        };
                        await Bounded($"container {i}", () => RunToEnd(session, settings));
                    }
                    break;
                case "running":
                    left = session.CreateContainer(new ContainerSettings(Image) { InitProcess = Process("sleep", "600") });
                    await Bounded("container", () => left.Start());
                    await Task.Delay(TimeSpan.FromSeconds(2));
                    break;
                case "stopped-first":
                    var stopped = session.CreateContainer(new ContainerSettings(Image) { InitProcess = Process("sleep", "600") });
                    await Bounded("container", () => stopped.Start());
                    await Task.Delay(TimeSpan.FromSeconds(2));
                    await Bounded("stop the container", () => stopped.Stop(Signal.SIGTERM, TimeSpan.FromSeconds(10)));
                    await Bounded("delete the container", () => stopped.Delete(DeleteContainerOption.Force));
                    stopped.Dispose();
                    break;
                case "guest-poweroff":
                    // sysrq's o powers the machine off at once from the kernel; the container exits with the machine, so its end is not waited on
                    var off = session.CreateContainer(new ContainerSettings(Image)
                    {
                        Privileged = true,
                        InitProcess = Process("sh", "-c", "echo 1 > /proc/sys/kernel/sysrq; sync; echo o > /proc/sysrq-trigger; sleep 30"),
                    });
                    await Bounded("container", () => off.Start());
                    await Task.Delay(TimeSpan.FromSeconds(10));
                    result["afterPoweroff"] = ComputeSystemsText();
                    break;
                default:
                    throw new ArgumentException($"the variant {variant} is not idle, running, stopped-first, guest-poweroff, plan9-nat, shares, shares-bridged or long");
            }
            result["deviceHost"] = DeviceHosts();
            var watch = Stopwatch.StartNew();
            Save();
            var terminate = Task.Run(() => session.Terminate());
            if (await Task.WhenAny(terminate, Task.Delay(Call)) != terminate)
            {
                result["terminate"] = "hung";
                result["terminateMs"] = watch.ElapsedMilliseconds;
                Save();
                return 3;
            }
            try
            {
                await terminate;
                result["terminate"] = "clean";
            }
            catch (Exception e)
            {
                result["terminate"] = "error";
                result["error"] = $"0x{e.HResult:X8} {e.Message}";
            }
            result["terminateMs"] = watch.ElapsedMilliseconds;
            result["afterTerminate"] = ComputeSystemsText();
            Save();
            try { await Bounded("release", () => session.Dispose()); } catch (TimeoutException e) { result["release"] = e.Message; }
            Save();
            return 0;
        }
        catch (Exception e)
        {
            result["failed"] = $"0x{e.HResult:X8} {e.GetType().Name}: {e.Message}";
            Save();
            return 1;
        }
    }

    /// <summary>The dllhost.exe processes that hold WSL's device host (wsldevicehost.dll), as "id" each; "none" when there is none.</summary>
    static string DeviceHosts()
    {
        var found = new List<string>();
        foreach (var host in System.Diagnostics.Process.GetProcessesByName("dllhost"))
        {
            try
            {
                if (host.Modules.Cast<ProcessModule>().Any(m => m.ModuleName.Equals("wsldevicehost.dll", StringComparison.OrdinalIgnoreCase)))
                    found.Add(host.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                found.Add($"{host.Id} unread ({e.Message})");
            }
        }
        return found.Count == 0 ? "none" : "dllhost " + string.Join(", ", found);
    }

    static ProcessSettings Process(params string[] commandLine) => new() { CommandLine = commandLine.ToList(), OutputMode = ProcessOutputMode.Event };

    static async Task RunToEnd(Session session, ContainerSettings settings)
    {
        var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var container = session.CreateContainer(settings);
        container.InitProcess.Exited += code => exited.TrySetResult(code);
        container.Start();
        await exited.Task;
        container.Delete(DeleteContainerOption.Force);
    }

    static async Task Bounded(string step, Action call, TimeSpan? limit = null) => await Bounded(step, () => { call(); return Task.CompletedTask; }, limit);

    static async Task Bounded(string step, Func<Task> call, TimeSpan? limit = null)
    {
        var task = Task.Run(call);
        if (await Task.WhenAny(task, Task.Delay(limit ?? Call)) != task)
            throw new TimeoutException($"the step '{step}' did not return within {(limit ?? Call).TotalSeconds:F0} s");
        await task;
    }

    /// <summary>The ids <c>hcsdiag list</c> prints, each a GUID at the start of a line; empty when it does not answer within 20 s.</summary>
    static HashSet<string> ComputeSystems() =>
        ComputeSystemsText().Split('\n').Select(l => l.Trim()).Where(l => Guid.TryParse(l.Split(' ', ',')[0], out _)).Select(l => l.Split(' ', ',')[0]).ToHashSet();

    static string ComputeSystemsText()
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "hcsdiag.exe"), "list") { RedirectStandardOutput = true, UseShellExecute = false };
        using var hcsdiag = System.Diagnostics.Process.Start(start)!;
        var output = hcsdiag.StandardOutput.ReadToEndAsync();
        if (!hcsdiag.WaitForExit(20_000)) { hcsdiag.Kill(); return "hcsdiag list did not answer within 20 s"; }
        return output.Result;
    }
}
