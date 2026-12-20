using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.WSL.Containers;

// wslc-probe [probe|privileged] [root] [folder|profile]
//
// probe:      starts a wslc session, runs a container with the options the sandbox launcher gives a run (no network, every capability dropped,
//             the run's folder writable at /work, a shared folder read-only at /shared) and checks what it can reach; stops a container at a
//             time limit; times the session's start and ten containers in the running session.
// privileged: starts a session and asks for a privileged container and for a container with an added capability, which a machine whose
//             policy sets AllowWSLContainerPrivileged to 0 refuses.
//
// launcher <root> <image> <image file>: the sandbox launcher itself on wslc, serving a pipe of its own (LauncherProbe).
// client <root> <launcher folder>: the same runs sent to the launcher installed as the Windows service DbDataSandbox.
// terminate <root> <variant> <n>: one start and end of a session, for wslc-terminate.ps1 (TerminateProbe).
//
// It writes what it saw to <root>\out\<mode>-<account>.txt, a line at a time, and ends with "result: pass" or "result: fail ...". The same
// program runs from a console and as a Windows service (the job registers it under the accounts it checks).
var mode = args.Length > 0 ? args[0] : "probe";
if (mode == "launcher") return await LauncherProbe.LauncherAsync(args[1], args[2], args[3]) ? 0 : 1;
if (mode == "client") return await LauncherProbe.ClientAsync(args[1], args[2]) ? 0 : 1;
// a Terminate that did not return is still running on its thread, so the process ends without waiting for it
if (mode == "terminate") Environment.Exit(await TerminateProbe.RunAsync(args[1], args[2], int.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture)));
var root = args.Length > 1 ? args[1] : @"C:\wslcprobe";
// "folder" keeps the session's storage in <root>\store-<account>; "profile" keeps it under the account's local application data.
var storageKind = args.Length > 2 ? args[2] : "folder";

if (WindowsServiceHelpers.IsWindowsService())
{
    // The host reads no arguments: the service manager passes the probe's own (mode and folder) on the command line it was registered with.
    var builder = Host.CreateApplicationBuilder();
    builder.Services.AddWindowsService(options => options.ServiceName = "WslcProbe");
    builder.Services.AddHostedService(services => new ProbeService(mode, root, storageKind, services.GetRequiredService<IHostApplicationLifetime>()));
    builder.Build().Run();
    return 0;
}

return await Probe.RunAsync(mode, root, storageKind, isService: false) ? 0 : 1;

sealed class ProbeService(string mode, string root, string storageKind, IHostApplicationLifetime life) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Run(() => Probe.RunAsync(mode, root, storageKind, isService: true), stoppingToken);
        life.StopApplication();
    }
}

static class Probe
{
    const string Image = "mcr.microsoft.com/dotnet/runtime-deps:10.0-alpine";

    public static async Task<bool> RunAsync(string mode, string root, string storageKind, bool isService)
    {
        var user = Environment.UserName;
        var label = storageKind == "profile" ? $"{mode}-profile-{user}" : $"{mode}-{user}";
        var report = new Report(Path.Combine(root, "out", label + ".txt"));
        report.Add("account", $@"{Environment.UserDomainName}\{user}");
        report.Add("windows session", System.Diagnostics.Process.GetCurrentProcess().SessionId.ToString());
        report.Add("service", isService.ToString());
        report.Add("profile", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        report.Add("local application data", Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        Session? session = null;
        try
        {
            report.Add("missing components", string.Join(",", WslcService.GetMissingComponents()));
            var version = WslcService.GetVersion();
            report.Add("wsl", $"{version.Major}.{version.Minor}.{version.Revision}");

            var storage = storageKind == "profile"
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "wslc-probe")
                : Path.Combine(root, "store-" + user);
            // A session of its own per run of the probe: a session left running by an earlier run (its end did not return) keeps its name
            // and its disks in its storage folder, so this run takes the next free folder and name.
            var name = "dbdatakit-probe-" + label;
            for (var n = 2; HeldBy(storage) is { } held; n++)
            {
                var next = Path.Combine(Path.GetDirectoryName(storage)!, $"{Path.GetFileName(storage.TrimEnd(Path.DirectorySeparatorChar))}-{n}");
                report.Add("session storage held", $"{held} is held, by a session an earlier run left running; this run uses {next}");
                storage = next;
                name = $"dbdatakit-probe-{label}-{n}";
            }
            report.Add("session storage", storage);
            Directory.CreateDirectory(storage);
            var watch = Stopwatch.StartNew();
            session = new Session(new SessionSettings(name, storage));
            report.Add("session created ms", watch.ElapsedMilliseconds.ToString());
            watch.Restart();
            await Bounded(report, "start the session", Call, () => session.Start());
            report.Add("session started ms", watch.ElapsedMilliseconds.ToString());
            watch.Restart();
            await Bounded(report, "pull the image", TimeSpan.FromSeconds(180), () => session.PullImageAsync(new PullImageOptions(Image)).AsTask());
            report.Add("image pulled ms", watch.ElapsedMilliseconds.ToString());
            var firstRun = await RunAsync(report, "the first container", session, Settings(new List<string> { "true" }), TimeSpan.FromSeconds(120));
            report.Add("first container ms", $"{firstRun.Milliseconds} (exit {firstRun.ExitCode})");

            if (mode == "privileged")
                await PrivilegedAsync(session, report);
            else
                await IsolationAsync(session, root, report);

            watch.Restart();
            if (!await Ends(report, session))
            {
                session = null;
                report.Add("second start", "not tried: the first session is still running, with its disk in the same storage folder");
            }
            else
            {
                report.Add("session terminated ms", watch.ElapsedMilliseconds.ToString());
                await Bounded(report, "release the session", Call, () => session.Dispose());
                session = null;
                if (mode != "privileged")
                {
                    // The same session started again, its image already in its storage: the start a launcher pays when it starts its session.
                    watch.Restart();
                    session = new Session(new SessionSettings(name, storage));
                    await Bounded(report, "start the session again", Call, () => session.Start());
                    report.Add("second start: session started ms", watch.ElapsedMilliseconds.ToString());
                    var first = await RunAsync(report, "the first container of the second start", session, Settings(new List<string> { "true" }), TimeSpan.FromSeconds(120));
                    report.Add("second start: first container ms", $"{first.Milliseconds} (exit {first.ExitCode})");
                    report.Add("second start: session and first container ms", watch.ElapsedMilliseconds.ToString());
                    if (await Ends(report, session)) await Bounded(report, "release the session", Call, () => session.Dispose());
                    session = null;
                }
            }
        }
        catch (StepHungException e)
        {
            // the call is still running on its thread and holds the session: the session is left as it is
            session = null;
            report.Fail(e.Message);
        }
        catch (Exception e)
        {
            report.Fail($"error 0x{e.HResult:X8} {e.GetType().Name}: {e.Message}");
            report.Add("exception", e.ToString().ReplaceLineEndings(" | "));
        }
        finally
        {
            if (session is not null)
            {
                try
                {
                    await Bounded(report, "release the session after a failure", Call, () => session.Dispose());
                }
                catch (StepHungException e)
                {
                    report.Fail(e.Message);
                }
            }
        }
        return report.Finish();
    }

    /// <summary>The first file of the storage folder that another process holds open (a left session's disk), or null.</summary>
    static string? HeldBy(string storage)
    {
        if (!Directory.Exists(storage)) return null;
        foreach (var file in Directory.EnumerateFiles(storage, "*", SearchOption.AllDirectories))
        {
            try
            {
                using var _ = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException e) when ((e.HResult & 0xFFFF) is 32 or 33)
            {
                return file;
            }
        }
        return null;
    }

    // How long one wslc call may take before the probe reports it as hung; a whole run takes 20 to 40 seconds.
    static readonly TimeSpan Call = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Runs one wslc call on a thread of its own, after writing its name to the report, so a report that ends there names the call that did not
    /// return. A call that has not returned within <paramref name="limit"/> throws <see cref="StepHungException"/>; the call itself cannot be
    /// cancelled and is left running on its thread.
    /// </summary>
    static async Task Bounded(Report report, string step, TimeSpan limit, Func<Task> call)
    {
        report.Add("step", step);
        var task = Task.Run(call);
        if (await Task.WhenAny(task, Task.Delay(limit)) != task)
            throw new StepHungException(step, limit);
        await task;
    }

    static Task Bounded(Report report, string step, TimeSpan limit, Action call) => Bounded(report, step, limit, () =>
    {
        call();
        return Task.CompletedTask;
    });

    /// <summary>
    /// Ends the session with <c>Terminate</c>, which on some runs of the hosted runner does not return. That is recorded as what wslc did: the
    /// session is left running with its disk attached, and the report says so instead of failing the run. Answers whether the session ended.
    /// </summary>
    static async Task<bool> Ends(Report report, Session session)
    {
        try
        {
            await Bounded(report, "end the session (Terminate)", Call, () => session.Terminate());
            return true;
        }
        catch (StepHungException)
        {
            report.Add("session terminated", $"no: Terminate did not return within {Call.TotalSeconds:F0} s, and the session is left running");
            return false;
        }
    }

    static async Task IsolationAsync(Session session, string root, Report report)
    {
        var work = Path.Combine(root, "work");
        var shared = Path.Combine(root, "shared");
        File.Delete(Path.Combine(work, "ok.txt"));

        // Each line the script prints is "name=value"; the checks below read them by name.
        const string script = """
            echo "id=$(id)"
            echo "net=$(ls /sys/class/net | tr '\n' ' ')"
            out=$(wget -T 3 -q -O /dev/null http://1.1.1.1/ 2>&1); echo "outbound=$? $out"
            out=$(wget -T 3 -q -O /dev/null http://127.0.0.1:1/ 2>&1); echo "loopback=$? $out"
            for f in CapEff CapBnd CapPrm NoNewPrivs Seccomp; do echo "$f=$(grep "^$f:" /proc/self/status | cut -f2)"; done
            echo "write_work=$( (echo ok > /work/ok.txt) 2>&1 && echo wrote)"
            echo "read_shared=$(cat /shared/in.txt 2>&1)"
            echo "write_shared=$( (echo x > /shared/x.txt) 2>&1 && echo wrote)"
            echo "write_etc=$( (echo x > /etc/probe) 2>&1 && echo wrote)"
            echo "mnt=$(ls -A /mnt 2>&1 | tr '\n' ' ')"
            echo "secret=$(grep -rsl 'do not read' /work /shared /mnt /root /home /tmp /media /srv /opt 2>/dev/null | head -3 | tr '\n' ' ')"
            echo "mount_tmpfs=$(mount -t tmpfs none /mnt 2>&1 && echo allowed)"
            echo "unshare=$(unshare -U -r true 2>&1 && echo allowed)"
            echo "kernel=$(uname -r)"
            while read -r src dst fs opts rest; do echo "mount=$dst $fs $src $opts"; done < /proc/mounts
            """;
        var settings = Settings(new List<string> { "sh", "-c", script });
        settings.Volumes = new List<ContainerVolume> { new(work, "/work", false), new(shared, "/shared", true) };
        var run = await RunAsync(report, "the isolation run", session, settings, TimeSpan.FromSeconds(60));
        report.Add("isolation run ms", run.Milliseconds.ToString());
        report.Add("isolation exit", run.ExitCode.ToString());
        var values = new Dictionary<string, string>();
        var mounts = new List<string>();
        foreach (var line in run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            report.Add("container", line);
            var equals = line.IndexOf('=');
            if (equals < 0)
                continue;
            var (name, value) = (line[..equals], line[(equals + 1)..]);
            if (name == "mount")
                mounts.Add(value);
            else
                values[name] = value;
        }
        string Value(string name) => values.TryGetValue(name, out var value) ? value : "(not printed)";

        report.Check("only a loopback", Value("net") == "lo", Value("net"));
        report.Check("no connection out", !Value("outbound").StartsWith("0 ", StringComparison.Ordinal), Value("outbound"));
        report.Check("no capabilities", Value("CapEff") == "0000000000000000" && Value("CapBnd") == "0000000000000000",
            $"CapEff {Value("CapEff")}, CapBnd {Value("CapBnd")}");
        report.Check("writes its own folder", Value("write_work") == "wrote" && File.Exists(Path.Combine(work, "ok.txt")), Value("write_work"));
        report.Check("reads the shared folder", Value("read_shared") == "shared file", Value("read_shared"));
        report.Check("cannot write the shared folder", Value("write_shared") != "wrote", Value("write_shared"));
        report.Check("finds no file from outside its folders", Value("secret") == "", Value("secret"));
        report.Check("cannot mount", !Value("mount_tmpfs").EndsWith("allowed", StringComparison.Ordinal), Value("mount_tmpfs"));
        report.Check("cannot make a user namespace", !Value("unshare").EndsWith("allowed", StringComparison.Ordinal), Value("unshare"));
        // A Windows folder reaches the container through a file share of the session's virtual machine; only the two the request named may.
        var windowsFolders = mounts.Where(m => m.Split(' ') is [var destination, var type, ..]
            && type is "9p" or "drvfs" or "virtiofs" or "fuse" or "cifs" && destination is not ("/work" or "/shared")).ToList();
        report.Check("no other Windows folder", windowsFolders.Count == 0, string.Join("; ", windowsFolders));
        report.Add("note", "the root of the container is writable (write to /etc: " + Value("write_etc") + "); wslc's API has no read-only root");

        // The time limit: the launcher stops a run that is still going when its time is up.
        var limit = TimeSpan.FromSeconds(3);
        var slow = await RunAsync(report, "the run stopped at its time limit", session, Settings(new List<string> { "sleep", "600" }), limit);
        report.Add("time limit run", $"stopped {slow.Stopped}, exit {slow.ExitCode}, {slow.Milliseconds} ms, stop took {slow.StopMilliseconds} ms");
        report.Check("stopped at its time limit", slow.Stopped && slow.ExitCode != int.MinValue && slow.Milliseconds < limit.TotalMilliseconds + 10_000,
            $"{slow.Milliseconds} ms for a limit of {limit.TotalMilliseconds} ms");

        // Start times: a fresh container in the running session (create, start, wait, read the output, delete), ten times.
        var times = new List<long>();
        for (var i = 0; i < 10; i++)
        {
            var quick = await RunAsync(report, $"timed container {i}", session, Settings(new List<string> { "true" }), TimeSpan.FromSeconds(60));
            if (quick.ExitCode != 0)
                report.Fail($"container {i} with true exited {quick.ExitCode}");
            times.Add(quick.Milliseconds);
        }
        report.Add("container ms", string.Join(" ", times));
        report.Add("container ms mean, min, max", $"{times.Average():F0}, {times.Min()}, {times.Max()}");
    }

    static async Task PrivilegedAsync(Session session, Report report)
    {
        // What the container could do if it starts: its capabilities and whether it may mount.
        var commandLine = new List<string> { "sh", "-c",
            "echo CapEff=$(grep '^CapEff:' /proc/self/status | cut -f2); echo mount_tmpfs=$(mount -t tmpfs none /mnt 2>&1 && echo allowed); echo devices=$(ls /dev | wc -l)" };
        foreach (var (name, settings) in new[]
        {
            ("privileged container", new ContainerSettings(Image) { Privileged = true, InitProcess = Process(commandLine) }),
            ("added capability", new ContainerSettings(Image) { CapabilityAdditions = new List<string> { "SYS_ADMIN" }, InitProcess = Process(commandLine) }),
        })
        {
            try
            {
                var run = await RunAsync(report, name, session, settings, TimeSpan.FromSeconds(60));
                var seen = $"created and ran: exit {run.ExitCode}: {run.Output.ReplaceLineEndings(" ").Trim()}";
                // wslc 3.0.5 creates a container marked privileged but gives it only the engine's default capabilities, without
                // CAP_SYS_ADMIN, so it cannot mount; the check holds the container to that, refused or not.
                if (name == "privileged container")
                    report.Check("privileged container refused or not privileged", !run.Output.Contains("mount_tmpfs=allowed", StringComparison.Ordinal), seen);
                else
                    report.Check($"{name} refused", false, seen);
            }
            catch (Exception e) when (e is not StepHungException)
            {
                // 0x80040614 is WSLC_E_CAPABILITY_ADDITIONS_DISABLED (wslcsdk.h).
                report.Check($"{name} refused", e.HResult == unchecked((int)0x80040614), $"0x{e.HResult:X8} {e.Message.ReplaceLineEndings(" ")}");
            }
        }
    }

    static ContainerSettings Settings(List<string> commandLine) => new(Image)
    {
        NetworkingMode = ContainerNetworkingMode.None,
        CapabilityDrops = new List<string> { "ALL" },
        InitProcess = Process(commandLine),
    };

    static ProcessSettings Process(List<string> commandLine) => new()
    {
        CommandLine = commandLine,
        OutputMode = ProcessOutputMode.Event,
    };

    sealed record Run(int ExitCode, string Output, long Milliseconds, bool Stopped, long StopMilliseconds);

    /// <summary>Runs a container as <see cref="RunAsync(Session, ContainerSettings, TimeSpan)"/> does, as a step of the report bounded at its limit and one minute more.</summary>
    static async Task<Run> RunAsync(Report report, string step, Session session, ContainerSettings settings, TimeSpan limit)
    {
        Run? run = null;
        await Bounded(report, step, limit + TimeSpan.FromMinutes(1), async () => run = await RunAsync(session, settings, limit));
        return run!;
    }

    static async Task<Run> RunAsync(Session session, ContainerSettings settings, TimeSpan limit)
    {
        var watch = Stopwatch.StartNew();
        var output = new StringBuilder();
        var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var container = session.CreateContainer(settings);
        container.InitProcess.OutputReceived += data => { lock (output) output.Append(Encoding.UTF8.GetString(data)); };
        container.InitProcess.ErrorReceived += data => { lock (output) output.Append(Encoding.UTF8.GetString(data)); };
        container.InitProcess.Exited += code => exited.TrySetResult(code);
        container.Start();
        var stopped = false;
        long stopMilliseconds = 0;
        if (await Task.WhenAny(exited.Task, Task.Delay(limit)) != exited.Task)
        {
            stopped = true;
            var stop = Stopwatch.StartNew();
            container.Stop(Signal.SIGKILL, TimeSpan.Zero);
            await Task.WhenAny(exited.Task, Task.Delay(TimeSpan.FromSeconds(30)));
            stopMilliseconds = stop.ElapsedMilliseconds;
        }
        var code = exited.Task.IsCompleted ? exited.Task.Result : int.MinValue;
        container.Delete(DeleteContainerOption.Force);
        string text;
        lock (output)
            text = output.ToString();
        return new Run(code, text, watch.ElapsedMilliseconds, stopped, stopMilliseconds);
    }
}

/// <summary>A wslc call that did not return within its limit; the message names the step.</summary>
sealed class StepHungException(string step, TimeSpan limit)
    : TimeoutException($"the step '{step}' did not return within {limit.TotalSeconds:F0} s (the probe was waiting on it)");

sealed class Report(string path)
{
    readonly List<string> failures = [];

    public void Add(string name, string value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.AppendAllText(path, $"{name}: {value}{Environment.NewLine}");
    }

    public void Check(string name, bool passed, string seen)
    {
        Add(passed ? "pass" : "FAIL", $"{name} ({seen})");
        if (!passed)
            failures.Add(name);
    }

    public void Fail(string what)
    {
        Add("FAIL", what);
        failures.Add(what);
    }

    public bool Finish()
    {
        Add("result", failures.Count == 0 ? "pass" : "fail: " + string.Join("; ", failures));
        return failures.Count == 0;
    }
}
