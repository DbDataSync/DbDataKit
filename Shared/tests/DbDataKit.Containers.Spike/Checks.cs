using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging;
using Microsoft.WSL.Containers;

namespace DbDataKit.Containers.Spike;

/// <summary>
/// The checks that run inside the spike's service, where the wslc session is: each runs <c>spike-probe</c> in the service containers or in a
/// container of its own, judges what it printed, and saves its record (<see cref="CheckRecord"/>) with the probe's raw output beside it. The
/// checks that span a restart of the service or of WSL (S04, S05) run in phases, each adding to the record the earlier phase saved.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public sealed class Checks(SpikeSettings settings, SpikeSession session, ILogger<Checks> log)
{
    private const string Source = "service";
    private static readonly TimeSpan Short = TimeSpan.FromSeconds(60);

    private string A => SpikeSession.ServiceA;

    private string B => SpikeSession.ServiceB;

    public async Task<CheckRecord> RunAsync(string id, IReadOnlyDictionary<string, string> arguments)
    {
        var phase = arguments.TryGetValue("phase", out var p) ? p : null;
        var record = phase is null || phase == "before"
            ? new CheckRecord(id, Source, CheckTitles.Of(id))
            : CheckRecord.Load(settings.Results, id, Source) ?? new CheckRecord(id, Source, CheckTitles.Of(id));
        record.At = DateTimeOffset.UtcNow;
        try
        {
            await session.Ready;
            switch (id)
            {
                case "S02": S02(record); break;
                case "S04": await S04(record, phase ?? "before"); break;
                case "S05": await S05(record, phase ?? "before", arguments); break;
                case "S06": await S06(record); break;
                case "S07": await S07(record); break;
                case "S08": await S08(record); break;
                case "S09": await S09(record); break;
                case "S10": await S10(record); break;
                case "S11": await S11(record); break;
                case "S12": await S12(record); break;
                case "S13": await S13(record); break;
                case "S14": await S14(record); break;
                case "S25": await S25(record); break;
                case "S19": await S19AndS20(record, arguments); break;
                case "S21": await S21(record); break;
                case "S24": S24(record); break;
                default: record.Error($"The service runs no check {id}."); break;
            }
        }
        catch (Exception e)
        {
            log.LogError(e, "Check {Id} could not run.", id);
            record.Error("the check could not run", e);
        }
        record.Save(settings.Results);
        return record;
    }

    // ---- helpers ----

    /// <summary>Runs spike-probe in a service container, keeps its output in the raw file, and answers what it printed as JSON (null if it printed none).</summary>
    private async Task<JsonNode?> Probe(CheckRecord record, string container, TimeSpan timeout, params string[] arguments)
    {
        var exec = await session.ExecAsync(session.Service(container), ["spike-probe", .. arguments], timeout);
        record.Raw(settings.Results, $"{container}: spike-probe {string.Join(' ', arguments)}", exec.ToString());
        return Parse(exec.Stdout);
    }

    private static JsonNode? Parse(string text)
    {
        var start = text.IndexOf('{');
        if (start < 0) return null;
        try
        {
            return JsonNode.Parse(text[start..]);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string S(JsonNode? node, string path)
    {
        var current = node;
        foreach (var part in path.Split('.'))
        {
            if (current is JsonObject o && o.TryGetPropertyValue(part, out var next)) current = next;
            else if (current is JsonArray a && int.TryParse(part, out var i) && i < a.Count) current = a[i];
            else return "";
        }
        return current switch
        {
            null => "",
            JsonValue v => v.ToString(),
            _ => current.ToJsonString(),
        };
    }

    private static bool Ok(JsonNode? node) => S(node, "ok") == "true";

    /// <summary>A container of its own from one of the spike's images, with no network and every capability dropped, running spike-probe once.</summary>
    private async Task<(JsonNode? Json, SpikeSession.RunResult Run)> RunProbe(CheckRecord record, string image, string heading, TimeSpan timeout,
        IList<ContainerVolume>? volumes, IList<ContainerNamedVolume>? named, bool dropCapabilities, params string[] arguments)
    {
        var options = new ContainerSettings(image)
        {
            NetworkingMode = ContainerNetworkingMode.None,
            InitProcess = new ProcessSettings { CommandLine = ["spike-probe", .. arguments] },
        };
        if (dropCapabilities) options.CapabilityDrops = new List<string> { "ALL" };
        if (volumes is not null) options.Volumes = volumes;
        if (named is not null) options.NamedVolumes = named;
        var run = await session.RunAsync(options, timeout);
        record.Raw(settings.Results, $"{heading}: {image} spike-probe {string.Join(' ', arguments)}", $"exit {run.ExitCode} in {run.Milliseconds} ms{(run.TimedOut ? " (timed out)" : "")}\n{run.Output}");
        return (Parse(run.Output), run);
    }

    private static string AccessList(string path)
    {
        try
        {
            var rules = new DirectoryInfo(path).GetAccessControl().GetAccessRules(true, true, typeof(NTAccount)).Cast<FileSystemAccessRule>();
            return string.Join("; ", rules.Select(r => $"{r.IdentityReference.Value}: {r.AccessControlType} {r.FileSystemRights}{(r.IsInherited ? " (inherited)" : "")}"));
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or IdentityNotMappedException)
        {
            return "not readable: " + e.Message;
        }
    }

    // ---- the checks ----

    private void S02(CheckRecord r)
    {
        var identity = WindowsIdentity.GetCurrent();
        var version = WslcService.GetVersion();
        var windowsSession = System.Diagnostics.Process.GetCurrentProcess().SessionId;
        r.Measure("account", identity.Name)
            .Measure("windows session", windowsSession)
            .Measure("runs as a Windows service", WindowsServiceHelpers.IsWindowsService())
            .Measure("wsl", $"{version.Major}.{version.Minor}.{version.Revision}")
            .Measure("missing components", string.Join(",", WslcService.GetMissingComponents()))
            .Measure("session generation", session.Generation)
            .Measure("session start ms (with the containers)", session.LastStartMs)
            .Measure("session", $"{session.SessionName} in {session.Storage}")
            .Measure("storage access list", AccessList(session.Storage))
            .Measure("data folder access list", AccessList(settings.Data))
            .Measure("images", string.Join(", ", session.Current.GetImages().Select(i => i.Name)));
        r.Require(identity.Name.StartsWith(@"NT SERVICE\", StringComparison.OrdinalIgnoreCase), $"the service runs under a virtual account (it runs as {identity.Name})");
        r.Require(windowsSession == 0, $"the service runs in Windows session 0 (it runs in {windowsSession})");
        r.Require(WindowsServiceHelpers.IsWindowsService(), "the program runs as a Windows service");
    }

    private async Task S04(CheckRecord r, string phase)
    {
        var ids = string.Join(", ", new[] { A, B }.Select(n => $"{n} {session.Service(n).Id[..12]}"));
        if (phase == "before")
        {
            var marker = $"S04 before the restart, process {Environment.ProcessId}, {DateTimeOffset.UtcNow:O}";
            await Probe(r, A, Short, "marker", "--dir", "/data", "--write", marker);
            r.Measure("before: process", Environment.ProcessId).Measure("before: containers", ids).Measure("before: marker", marker);
            r.Measured();
            return;
        }
        var found = string.Join(", ", session.FoundAtStart.Select(f => $"{f.Key} {f.Value}"));
        var data = await Probe(r, A, Short, "marker", "--dir", "/data", "--read");
        var health = await Probe(r, B, Short, "call", "--url", "http://svc-a:8080/health", "--no-proxy");
        var survived = session.FoundAtStart.Values.All(v => v == "Running");
        r.Measure($"{phase}: process", Environment.ProcessId)
            .Measure($"{phase}: containers found by the new process", found)
            .Measure($"{phase}: the containers survived", survived ? "yes" : "no")
            .Measure($"{phase}: containers now", ids)
            .Measure($"{phase}: session start ms of the new process", session.LastStartMs)
            .Measure($"{phase}: the volume kept the marker", S(data, "text") == r.Measurements.GetValueOrDefault("before: marker") ? "yes" : "no: " + S(data, "text"));
        r.Require(Ok(health), $"{phase}: the services answer each other after the restart");
        r.Measured();
    }

    private async Task S05(CheckRecord r, string phase, IReadOnlyDictionary<string, string> arguments)
    {
        if (phase == "before")
        {
            var marker = $"S05 before, {DateTimeOffset.UtcNow:O}";
            await Probe(r, A, Short, "marker", "--dir", "/data", "--write", marker);
            r.Measure("before: generation", session.Generation).Measure("before: marker", marker);
            r.Measured();
            return;
        }
        var at = arguments.TryGetValue("at", out var text) ? DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(text, System.Globalization.CultureInfo.InvariantCulture)) : (DateTimeOffset?)null;
        var before = int.Parse(r.Measurements.GetValueOrDefault("before: generation", "0"), System.Globalization.CultureInfo.InvariantCulture);
        var ended = session.Generation > before;
        r.Measure($"{phase}: the session ended", ended ? "yes" : "no (the session kept running)")
            .Measure($"{phase}: how the end was seen", session.LastEnd ?? "")
            .Measure($"{phase}: generation", session.Generation);
        if (ended && at is not null)
        {
            if (session.LastEndAt is { } endAt) r.Measure($"{phase}: end seen after ms", (long)(endAt - at.Value).TotalMilliseconds);
            if (session.LastStarted is { } startedAt) r.Measure($"{phase}: back after ms", (long)(startedAt - at.Value).TotalMilliseconds);
        }
        r.Measure($"{phase}: session start ms", session.LastStartMs);
        var data = await Probe(r, A, Short, "marker", "--dir", "/data", "--read");
        var health = await Probe(r, B, Short, "call", "--url", "http://svc-a:8080/health", "--no-proxy");
        r.Measure($"{phase}: the volume kept the marker", S(data, "text") == r.Measurements.GetValueOrDefault("before: marker") ? "yes" : "no: " + S(data, "text"));
        r.Require(Ok(health), $"{phase}: the services run and answer each other");
        r.Measured();
        // the next phase compares with this one
        r.Measure("before: generation", session.Generation);
    }

    private async Task S06(CheckRecord r)
    {
        var a = await Probe(r, A, Short, "inspect");
        var b = await Probe(r, B, Short, "inspect");
        var images = settings.Images;
        foreach (var (name, json, uid, image) in new[] { (A, a, images.ServiceAUid, images.ServiceA), (B, b, images.ServiceBUid, images.ServiceB) })
        {
            var user = ImageUser(name);
            r.Measure($"{name}: image USER", user).Measure($"{name}: runs as", $"uid {S(json, "uid")} gid {S(json, "gid")} groups {S(json, "groups")}");
            r.Require(S(json, "uid") == uid.ToString(System.Globalization.CultureInfo.InvariantCulture), $"{name} runs as its image's user {uid} (it runs as {S(json, "uid")})");
        }
        r.Require(S(a, "uid") != S(b, "uid"), "the two services run as different users");
    }

    private string ImageUser(string container)
    {
        try
        {
            using var inspect = JsonDocument.Parse(session.Service(container).Inspect());
            return inspect.RootElement.TryGetProperty("Config", out var config) && config.TryGetProperty("User", out var user) ? user.ToString() : "(not in the inspect data)";
        }
        catch (Exception e) when (e is JsonException || SpikeSession.IsWslc(e))
        {
            return "(not read: " + e.Message + ")";
        }
    }

    private async Task S07(CheckRecord r)
    {
        var images = settings.Images;
        var marker = $"S07 {DateTimeOffset.UtcNow:O}";
        var a = await Probe(r, A, Short, "marker", "--dir", "/data", "--write", marker);
        var b = await Probe(r, B, Short, "marker", "--dir", "/data", "--read");
        r.Measure("first service's volume", S(a, "stat") + "; " + S(a, "mount"))
            .Measure("second service's volume", S(b, "stat") + "; " + S(b, "mount"));
        r.Require(Ok(a), "the first service writes its volume");
        r.Require(S(a, "stat").Contains($"owner {images.ServiceAUid}:{images.ServicesGid}", StringComparison.Ordinal), $"the first service's volume is owned by {images.ServiceAUid}:{images.ServicesGid}");
        r.Require(S(b, "stat").Contains($"owner {images.ServiceBUid}:{images.ServicesGid}", StringComparison.Ordinal), $"the second service's volume is owned by {images.ServiceBUid}:{images.ServicesGid}");
        r.Require(S(b, "text") != marker, "the second service does not see the first service's data at /data");

        // The first service's volume mounted by mistake into a container of the second service's image: what its user may do there.
        var (intruder, run) = await RunProbe(r, images.ServiceB, "the first volume in the second image", Short, null,
            [new ContainerNamedVolume(SpikeSession.VolumeA, "/other", false)], true, "marker", "--dir", "/other", "--write", "intruder");
        r.Measure("the second image's user on the first volume", run.ExitCode == int.MinValue ? "timed out"
            : $"exit {run.ExitCode}: {(Ok(intruder) ? "could write" : "could not write: " + S(intruder, "error").Split(" | ")[0])}; {S(intruder, "stat")}");

        // The session ended and started again: the volume keeps its data. A session whose end does not return is left by the service, which starts
        // a session of the next name and folder with new volumes: that is recorded as what wslc did, and the data is not looked for.
        var leftBefore = session.Left.Length;
        var restartMs = session.Restart();
        r.Measure("session restart ms (with the containers)", restartMs);
        if (session.Left.Length > leftBefore)
        {
            r.Measure("the session's end before the restart", "did not return within 60 s: " + session.Left[^1]);
            r.Detail($"The restart started a new session, {session.SessionName} in {session.Storage}, with new volumes, so whether the volume kept its data was not checked.");
            return;
        }
        var after = await Probe(r, A, Short, "marker", "--dir", "/data", "--read");
        r.Require(S(after, "text") == marker, $"the first service's volume kept its data across a session restart (it read '{S(after, "text")}')");
    }

    private async Task S08(CheckRecord r)
    {
        var folder = Path.Combine(settings.ConfigFolder, "svc-a");
        var file = Path.Combine(folder, "spike-marker.txt");
        var fromWindows = $"from Windows {DateTimeOffset.UtcNow:O}";
        File.WriteAllText(file, fromWindows);
        var read = await Probe(r, A, Short, "marker", "--dir", "/config", "--read");
        r.Measure("the host folder inside", S(read, "stat") + "; " + S(read, "mount")).Measure("a file Windows wrote, inside", S(read, "file"));
        r.Require(S(read, "text") == fromWindows, "the container reads what Windows wrote in its configuration folder");
        var fromContainer = $"from the container {DateTimeOffset.UtcNow:O}";
        var wrote = await Probe(r, A, Short, "marker", "--dir", "/config", "--write", fromContainer);
        var seen = File.Exists(file) ? File.ReadAllText(file) : "(no file)";
        r.Require(Ok(wrote) && seen == fromContainer, $"Windows reads what the container wrote (it read '{seen}')");
        try
        {
            r.Measure("owner on Windows of the file the container wrote", new FileInfo(file).GetAccessControl().GetOwner(typeof(NTAccount))?.Value);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IdentityNotMappedException)
        {
            r.Measure("owner on Windows of the file the container wrote", "not readable: " + e.Message);
        }
        foreach (var (dir, label) in new[] { ("/config", "host folder"), ("/data", "volume (ext4)") })
        {
            var bench = await Probe(r, A, TimeSpan.FromMinutes(5), "files", "--dir", dir, "--count", "500", "--size", "1024");
            r.Measure($"{label}: 500 files of 1 KiB, write / read / delete ms", $"{S(bench, "writeMs")} / {S(bench, "readMs")} / {S(bench, "deleteMs")}");
            r.Require(Ok(bench), $"the small-file run in the {label} finished");
        }
    }

    private async Task S09(CheckRecord r)
    {
        var ab = await Probe(r, A, Short, "call", "--url", "http://svc-b:8080/health", "--no-proxy");
        var ba = await Probe(r, B, Short, "call", "--url", "http://svc-a:8080/health", "--no-proxy");
        var socket = await Probe(r, B, Short, "call", "--unix", "/shared/svc-a.sock", "--path", "/health");
        var dns = await Probe(r, B, Short, "dns", "--name", "svc-a");
        r.Measure("svc-a by name from svc-b", S(dns, "names.0.addresses"))
            .Measure("svc-a to svc-b ms", S(ab, "ms")).Measure("svc-b to svc-a ms", S(ba, "ms")).Measure("over the shared socket ms", S(socket, "ms"));
        r.Require(Ok(ab), "the first service reaches the second by name: " + S(ab, "error"));
        r.Require(Ok(ba), "the second service reaches the first by name: " + S(ba, "error"));
        r.Require(Ok(socket), "the second service reaches the first over a Unix socket on the shared volume: " + S(socket, "error"));
    }

    private async Task S10(CheckRecord r)
    {
        var images = settings.Images;
        var create = new List<long>();
        var delete = new List<long>();
        var runs = new List<long>();
        for (var i = 1; i <= 20; i++)
        {
            var name = $"spike-run-{i}";
            var made = session.CreateVolume(name, images.RunUid, images.RunUid, 256UL << 20);
            if (made >= 0) create.Add(made);
            if (i <= 3)
            {
                var (json, run) = await RunProbe(r, images.Run, $"run {i} with its own volume", Short, null,
                    [new ContainerNamedVolume(name, "/work", false)], true, "marker", "--dir", "/work", "--write", $"run {i}");
                runs.Add(run.Milliseconds);
                r.Require(Ok(json), $"run {i} writes its own volume: {S(json, "error")}");
            }
            var watch = Stopwatch.StartNew();
            session.Current.DeleteVhdVolume(name);
            delete.Add(watch.ElapsedMilliseconds);
        }
        static string Stats(List<long> v) => v.Count == 0 ? "none" : $"mean {v.Average():F0}, min {v.Min()}, max {v.Max()} (n {v.Count})";
        r.Measure("make a 256 MiB volume ms", Stats(create)).Measure("remove a volume ms", Stats(delete)).Measure("a run with its own volume ms", Stats(runs));

        // A run folder on the host, with a socket the Runner's container listens on in it.
        var folder = Path.Combine(settings.RunsFolder, "run-1");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        using var server = session.StartBackground(session.Service(A), ["spike-probe", "serve", "--name", "runner", "--socket", "/runs/run-1/runner.sock"]);
        JsonNode? own = null;
        for (var i = 0; i < 15 && !Ok(own); i++)
        {
            await Task.Delay(1000);
            own = await Probe(r, A, Short, "call", "--unix", "/runs/run-1/runner.sock", "--path", "/health");
        }
        r.Measure("the Runner's container listens on a socket in a host folder", Ok(own) ? "yes" : "no: " + S(own, "error"));
        var (reach, _) = await RunProbe(r, images.Run, "a run reaching the Runner's socket in its host folder", Short,
            [new ContainerVolume(folder, "/work", false)], null, true, "call", "--unix", "/work/runner.sock", "--path", "/health");
        r.Measure("a run reaches that socket through its own mount of the folder", Ok(reach) ? "yes" : "no: " + S(reach, "error").Split(" | ")[0]);
        var (mounts, _) = await RunProbe(r, images.Run, "a run's mounts", Short, [new ContainerVolume(folder, "/work", false)], null, true, "inspect");
        var foreign = (mounts?["mounts"] as JsonArray)?.Select(m => m?.ToString() ?? "")
            .Where(m => m.Split(' ') is [var target, var type, ..] && type is "9p" or "virtiofs" or "drvfs" or "fuse" or "cifs" && target != "/work").ToList() ?? [];
        r.Measure("a run's Windows folders other than its own", foreign.Count == 0 ? "none" : string.Join("; ", foreign));
        r.Require(foreign.Count == 0, "a run sees no Windows folder but its own");
        try
        {
            server.Signal(Signal.SIGKILL);
        }
        catch (Exception e) when (SpikeSession.IsWslc(e))
        {
            log.LogInformation(e, "The socket server had ended.");
        }
        r.Measured();
    }

    private async Task S11(CheckRecord r)
    {
        var images = settings.Images;
        var service = await Probe(r, A, TimeSpan.FromMinutes(3), "inspect", "--setuid");
        var (defaults, _) = await RunProbe(r, images.Base, "wslc's defaults (no capability dropped)", TimeSpan.FromMinutes(3), null, null, false, "inspect", "--setuid");
        var (run, _) = await RunProbe(r, images.Run, "a run", Short, null, null, true, "inspect");
        foreach (var (label, json) in new[] { ("service (every capability dropped)", service), ("wslc's defaults", defaults), ("run image", run) })
        {
            r.Measure($"{label}: user", $"{S(json, "uid")}:{S(json, "gid")}")
                .Measure($"{label}: effective capabilities", S(json, "capEff"))
                .Measure($"{label}: bounding capabilities", S(json, "capBnd"))
                .Measure($"{label}: no_new_privs", S(json, "noNewPrivs"))
                .Measure($"{label}: seccomp", S(json, "seccomp") + " filters " + S(json, "seccompFilters"))
                .Measure($"{label}: AppArmor", S(json, "apparmor"))
                .Measure($"{label}: writes the image's root", S(json, "rootWritable"))
                .Measure($"{label}: user namespace", S(json, "unshareUserNamespace"))
                .Measure($"{label}: mount", S(json, "mountTmpfs"))
                .Measure($"{label}: cgroup memory.max / pids.max", $"{S(json, "memoryMax")} / {S(json, "pidsMax")}");
        }
        var setuid = (service?["setuidFiles"] as JsonArray)?.Select(f => f?.ToString()).ToList() ?? [];
        r.Measure("setuid or setgid files in the service image", setuid.Count == 0 ? "none" : $"{setuid.Count}: {string.Join(", ", setuid.Take(15))}");
        r.Measure("kernel", S(service, "kernel"));
        r.Measured();
    }

    private async Task S12(CheckRecord r)
    {
        var images = settings.Images;
        r.Measure("session memory MB", settings.SessionMemoryMb).Measure("VM memory MB seen by the service before", Soak.VmMemoryMb()?.ToString() ?? "not readable");
        var options = new ContainerSettings(images.Run)
        {
            Name = "spike-hog",
            NetworkingMode = ContainerNetworkingMode.None,
            CapabilityDrops = new List<string> { "ALL" },
            InitProcess = new ProcessSettings { CommandLine = ["spike-probe", "hog", "--step-mb", "64"] },
        };
        var generation = session.Generation;
        var run = await session.RunAsync(options, TimeSpan.FromMinutes(2));
        var last = run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault(l => l.StartsWith('{')) ?? "";
        r.Raw(settings.Results, "the memory hog", $"exit {run.ExitCode} in {run.Milliseconds} ms\n{string.Join('\n', run.Output.Split('\n').TakeLast(20))}");
        r.Measure("the hog's end", run.TimedOut ? "still running after 2 minutes (stopped)" : $"exit {run.ExitCode} after {run.Milliseconds} ms")
            .Measure("the hog held before it ended", Parse(last) is { } json ? S(json, "heldMb") + " MiB" : "(no line)");
        var duringMb = Soak.VmMemoryMb();
        r.Measure("VM memory MB seen by the service after", duringMb?.ToString() ?? "not readable");

        // Whether the session itself outlived the hog is part of what this check finds. In some runs the session's VM stopped answering when the
        // hog reached the session's memory: the container ended with 137 and every object of that session answered "disconnected" afterwards.
        // The watchdog then starts the session again with new containers, and the services are asked in that session.
        if (session.Answers() && session.Generation == generation)
        {
            r.Measure("the session outlived the hog", "yes");
        }
        else
        {
            r.Measure("the session outlived the hog", "no: " + (session.LastEnd ?? "it ended"));
            var watch = Stopwatch.StartNew();
            var back = await session.WaitForGenerationAfterAsync(generation, TimeSpan.FromMinutes(3));
            r.Measure("the session and its services back after the hog ms", back ? watch.ElapsedMilliseconds : "not within 3 minutes: " + (session.StartError ?? "no start error"));
            r.Require(back, "the service started the session again within 3 minutes after it ended with the hog");
            if (!back) return;
        }
        foreach (var name in new[] { A, B })
        {
            string state;
            try
            {
                state = session.Service(name).State.ToString();
            }
            catch (Exception e) when (SpikeSession.IsWslc(e))
            {
                state = "unknown: " + e.Message;
            }
            r.Measure($"{name} after", state);
        }
        var health = await Probe(r, B, Short, "call", "--url", "http://svc-a:8080/health", "--no-proxy");
        r.Measure("the services answer each other after", Ok(health) ? "yes" : "no: " + S(health, "error"))
            .Measure("session generation after", session.Generation)
            .Measure("how the session last ended", session.LastEnd ?? "it did not end");
        r.Measured();
    }

    private async Task S13(CheckRecord r)
    {
        var host = settings.HostLoopbackName;
        var dns = await Probe(r, A, Short, "dns", "--name", host);
        var ping = await Probe(r, A, Short, "tcp", $"{host}:{settings.Ports.HostLoopback}", "--send", "PING");
        r.Measure($"{host} resolves to", S(dns, "names.0.addresses") is { Length: > 0 } a ? a : S(dns, "names.0.error"))
            .Measure("the host's listener on 127.0.0.1 answered", S(ping, "results.0.answer") is { Length: > 0 } answer ? answer : S(ping, "results.0.error"))
            .Measure("session generation (1 is the session's first start in this process)", session.Generation);
        r.Require(S(ping, "results.0.answer").StartsWith("PONG", StringComparison.Ordinal), "a container reaches a listener on the Windows host's 127.0.0.1 through host loopback");

        // Every TCP listener on the host that a loopback caller could reach, tried from the container.
        var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
            .Where(e => System.Net.IPAddress.IsLoopback(e.Address) || e.Address.Equals(System.Net.IPAddress.Any) || e.Address.Equals(System.Net.IPAddress.IPv6Any))
            .GroupBy(e => e.Port).Select(g => (Port: g.Key, LoopbackOnly: g.All(e => System.Net.IPAddress.IsLoopback(e.Address)))).OrderBy(p => p.Port).Take(80).ToList();
        var scan = await Probe(r, A, TimeSpan.FromMinutes(5), ["tcp", .. listeners.Select(l => $"{host}:{l.Port}"), "--timeout-ms", "1500"]);
        var reached = (scan?["results"] as JsonArray)?.Where(x => S(x, "connected") == "true").Select(x => S(x, "target").Split(':')[^1]).ToHashSet() ?? [];
        r.Measure("host listeners tried", listeners.Count)
            .Measure("reached, listening on the host's loopback only", string.Join(" ", listeners.Where(l => l.LoopbackOnly && reached.Contains(l.Port.ToString())).Select(l => l.Port)))
            .Measure("reached, listening on every address", string.Join(" ", listeners.Where(l => !l.LoopbackOnly && reached.Contains(l.Port.ToString())).Select(l => l.Port)))
            .Measure("not reached", string.Join(" ", listeners.Where(l => !reached.Contains(l.Port.ToString())).Select(l => l.Port)));
    }

    /// <summary>
    /// The host channel (S25), in a wslc session of its own with host loopback off: a relay the host starts in each service container, two
    /// container networks, and a run on its own volume reaching the Runner's container through relays the host carries (<see cref="HostChannelCheck"/>).
    /// While the services run, it also checks that a container of that session cannot reach the host's loopback.
    /// </summary>
    private async Task S25(CheckRecord r)
    {
        // a wslc call that never returns would hold the check, and with it spike.ps1, until the job's own limit: the check gets ten minutes,
        // and its raw file says which step it had reached
        var work = S25Async(r);
        if (await Task.WhenAny(work, Task.Delay(TimeSpan.FromMinutes(10))) != work)
        {
            r.Error("S25 did not finish within 10 minutes; the last step it reached is the last 'progress' entry of its raw file");
            return;
        }
        await work;
    }

    private async Task S25Async(CheckRecord r)
    {
        var report = new RecordReport(r, settings.Results, log);
        report.Progress("a second wslc session, with no host loopback");
        var (host, startMs, loadMs) = await WslcHostContainers.StartAsync(settings, session.SessionName + "-s25", settings.Storage + "-s25", log);
        r.Measure("0. a second wslc session (no host loopback) started ms", startMs).Measure("0. the spike's images loaded into it ms", loadMs);
        try
        {
            var images = settings.Images;
            var check = new HostChannelCheck(host, report, new HostChannelImages(images.Base, images.ServiceA, images.ServiceB, images.Run, images.RunUid));
            await check.RunAsync(async containers =>
            {
                var name = settings.HostLoopbackName;
                var dns = (await containers.ExecAsync(HostChannelCheck.SvcA, ["spike-probe", "dns", "--name", name], null, Short)).Json;
                var tcp = (await containers.ExecAsync(HostChannelCheck.SvcA, ["spike-probe", "tcp", $"169.254.73.254:{settings.Ports.HostLoopback}",
                    "--send", "PING", "--timeout-ms", "3000"], null, Short)).Json;
                var answer = HostChannelCheck.S(tcp, "results.0.answer");
                r.Measure($"host loopback off: {name} resolves", HostChannelCheck.S(dns, "names.0.ok") == "true" ? HostChannelCheck.S(dns, "names.0.addresses") : "no: " + HostChannelCheck.S(dns, "names.0.error"))
                    .Measure("host loopback off: the host's listener on 127.0.0.1, at the address host loopback uses (169.254.73.254)",
                        answer.Length > 0 ? "answered: " + answer : "not reached: " + HostChannelCheck.S(tcp, "results.0.error"));
                r.Require(!answer.StartsWith("PONG", StringComparison.Ordinal), "with host loopback off, a container does not reach the host's loopback");
            });
        }
        finally
        {
            report.Progress("end the second session");
            var ended = await host.EndAsync(TimeSpan.FromSeconds(60));
            var stuck = $"it did not end within 60 s: its {host.EndStuckIn} had not returned, so the session is left with its disk attached";
            r.Measure("0. end the second session ms", ended?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? stuck);
            if (ended is null) session.Leave($"{session.SessionName}-s25 in {settings.Storage}-s25: {stuck} (S25)");
            report.Progress("the second session " + (ended is null ? $"did not end: its {host.EndStuckIn} had not returned" : "ended"));
        }
    }

    /// <summary>The host channel check's report, written into a check record.</summary>
    private sealed class RecordReport(CheckRecord record, string results, ILogger log) : IHostReport
    {
        public void Progress(string step)
        {
            log.LogInformation("S25: {Step}", step);
            record.Raw(results, "progress", step);
        }

        public IHostReport Measure(string name, object? value)
        {
            record.Measure(name, value);
            return this;
        }

        public void Require(bool holds, string what) => record.Require(holds, what);

        public void Raw(string heading, string text) => record.Raw(results, heading, text);
    }

    private async Task S14(CheckRecord r)
    {
        var domain = settings.Domain;
        var hasDomain = !settings.NoDomain && domain.Domain.Length > 0;
        var names = new List<string> { "mcr.microsoft.com", "github.com" };
        var srv = new List<string>();
        if (hasDomain)
        {
            names.Add(domain.Domain);
            srv.Add($"_ldap._tcp.dc._msdcs.{domain.Domain}");
            srv.Add($"_kerberos._tcp.{domain.Domain}");
        }
        var dns = await Probe(r, A, Short, ["dns", .. names.SelectMany(n => new[] { "--name", n }), .. srv.SelectMany(n => new[] { "--srv", n })]);
        foreach (var entry in (dns?["names"] as JsonArray) ?? [])
            r.Measure($"DNS {S(entry, "name")}", S(entry, "ok") == "true" ? S(entry, "addresses") : "failed: " + S(entry, "error"));
        var controllers = new List<string>();
        foreach (var entry in (dns?["srv"] as JsonArray) ?? [])
        {
            var records = (entry?["records"] as JsonArray)?.Select(x => x?.ToString() ?? "").ToList() ?? [];
            r.Measure($"SRV {S(entry, "name")}", records.Count > 0 ? string.Join("; ", records) : "failed: " + S(entry, "error"));
            r.Require(records.Count > 0, $"the domain's SRV records resolve in a container ({S(entry, "name")})");
            controllers.AddRange(records.Select(x => x.Split(':')[0]));
        }
        r.Measure("resolver", S(dns, "resolvConf"));
        var targets = new List<string> { "mcr.microsoft.com:443" };
        foreach (var dc in controllers.Distinct().Take(2)) targets.AddRange([$"{dc}:88", $"{dc}:389"]);
        if (hasDomain && domain.SqlServer.Length > 0) targets.Add(domain.SqlServer.Split(',')[0] + ":" + (domain.SqlServer.Contains(',') ? domain.SqlServer.Split(',')[1] : "1433"));
        var tcp = await Probe(r, A, Short, ["tcp", .. targets]);
        foreach (var entry in (tcp?["results"] as JsonArray) ?? [])
        {
            r.Measure($"TCP {S(entry, "target")}", S(entry, "connected") == "true" ? $"connected in {S(entry, "ms")} ms" : "failed: " + S(entry, "error"));
            r.Require(S(entry, "connected") == "true", $"a container connects to {S(entry, "target")}");
        }
        var web = await Probe(r, A, Short, "call", "--url", "https://mcr.microsoft.com/v2/");
        r.Measure("HTTPS to mcr.microsoft.com", S(web, "status") is { Length: > 0 } status ? $"status {status} in {S(web, "ms")} ms" : "failed: " + S(web, "error").Split(" | ")[0]);
        r.Require(S(web, "status").Length > 0, "a container reaches a web address over HTTPS");
        var inspect = await Probe(r, A, Short, "inspect");
        r.Measure("proxy variables in the container", S(inspect, "proxy"));
        if (!hasDomain) r.Detail("The domain's records, its controllers and SQL Server were not tried: no domain in the settings (-NoDomain).");
    }

    private async Task S19AndS20(CheckRecord r, IReadOnlyDictionary<string, string> arguments)
    {
        var s20 = new CheckRecord("S20", Source, CheckTitles.Of("S20"));
        var domain = settings.Domain;
        if (settings.NoDomain || domain.Domain.Length == 0 || domain.ServiceAccount.Length == 0)
        {
            r.Skip("no domain or service account in the settings");
            s20.Skip("no domain or service account in the settings").Save(settings.Results);
            return;
        }
        if (!arguments.TryGetValue("password", out var password) || password.Length == 0)
        {
            r.Error("spike.ps1 gave no password for the service account");
            s20.Skip("S19 had no password").Save(settings.Results);
            return;
        }
        var args = new List<string> { "spike-probe", "kerberos", "check", "--realm", domain.EffectiveRealm, "--account", domain.ServiceAccount, "--domain", domain.Domain };
        void Add(string option, string value)
        {
            if (value.Length > 0) args.AddRange([option, value]);
        }
        Add("--spn-host", domain.SpnHost);
        Add("--kvno", domain.ServiceAccountKvno > 0 ? domain.ServiceAccountKvno.ToString(System.Globalization.CultureInfo.InvariantCulture) : "");
        Add("--salt", domain.Salt);
        Add("--sql", domain.SqlServer);
        Add("--pg", domain.PostgresHost);
        Add("--pg-db", domain.PostgresHost.Length > 0 ? domain.PostgresDatabase : "");
        Add("--pg-user", domain.PostgresUser);
        Add("--http", domain.IisUrl);
        Add("--ldap", domain.Domain);
        Add("--ldap-user", domain.LdapUser);
        var exec = await session.ExecAsync(session.Service(A), args, TimeSpan.FromMinutes(4), password + "\n");
        r.Raw(settings.Results, "spike-probe kerberos check", exec.ToString());
        var json = Parse(exec.Stdout);
        foreach (var (step, value) in (json?["steps"] as JsonObject) ?? [])
            r.Detail($"{step}: {value}");
        r.Measure("ticket encryption", S(json, "ticketEncryption")).Measure("the key matches MIT ktutil's", S(json, "steps.the key matches MIT ktutil's"));
        r.Require(Ok(json), "kinit -k from the keytab gives an AES ticket");

        var any = false;
        foreach (var (name, value) in (json?["signIns"] as JsonObject) ?? [])
        {
            if (S(value, "skipped") is { Length: > 0 } why)
            {
                s20.Measure(name, "skipped: " + why);
                continue;
            }
            any = true;
            s20.Measure(name, Ok(value) ? value!.ToJsonString() : "failed: " + S(value, "error").Split(" | ")[0]);
            s20.Require(Ok(value), $"{name} signs in with the ticket");
        }
        if (!any) s20.Skip("no server named in the settings");
        s20.Save(settings.Results);
    }

    private async Task S21(CheckRecord r)
    {
        var domain = settings.Domain;
        if (settings.NoDomain || domain.SpnHost.Length == 0)
        {
            r.Skip("no SPN host in the settings");
            return;
        }
        var environment = new Dictionary<string, string>
        {
            ["KRB5_CONFIG"] = "/dev/shm/spike/krb5.conf",
            ["KRB5_KTNAME"] = "FILE:/dev/shm/spike/spike.keytab",
            ["KRB5CCNAME"] = "FILE:/dev/shm/spike/ccache",
        };
        var server = session.StartBackground(session.Service(A), ["spike-probe", "kerberos", "negotiate-serve", "--port", "8090", "--domain", domain.Domain], environment);
        JsonNode? health = null;
        for (var i = 0; i < 20 && !Ok(health); i++)
        {
            await Task.Delay(1000);
            health = await Probe(r, A, Short, "call", "--url", "http://127.0.0.1:8090/health", "--no-proxy");
        }
        r.Measure("the Negotiate endpoint", Ok(health) ? $"listening; from the second machine: http://{domain.SpnHost}:{settings.Ports.ServiceANegotiate}/whoami" : "not listening: " + S(health, "error"));
        r.Require(Ok(health), "the Negotiate endpoint started in the container");
        r.Detail("The endpoint stays up until the service stops; remote-check.ps1 signs in to it from the second machine (S21.remote).");
        GC.KeepAlive(server);
        r.Measured();
    }

    private void S24(CheckRecord r)
    {
        var file = Path.Combine(settings.Results, "soak.jsonl");
        if (!File.Exists(file))
        {
            r.Skip("the soak was not started (spike.ps1 soak)");
            return;
        }
        var samples = File.ReadAllLines(file).Select(l => Parse(l)).Where(j => j is not null).ToList();
        if (samples.Count == 0)
        {
            r.Skip("the soak has no sample yet");
            return;
        }
        var first = DateTimeOffset.Parse(S(samples[0], "utc"), System.Globalization.CultureInfo.InvariantCulture);
        var last = DateTimeOffset.Parse(S(samples[^1], "utc"), System.Globalization.CultureInfo.InvariantCulture);
        r.Measure("samples", samples.Count).Measure("hours", ((last - first).TotalHours).ToString("F1", System.Globalization.CultureInfo.InvariantCulture));
        foreach (var name in new[] { A, B })
        {
            var missed = samples.Count(s => S(s, $"{name}.answers") != "true");
            var drift = samples.Select(s => long.TryParse(S(s, $"{name}.clockDifferenceMs"), out var d) ? d : (long?)null).Where(d => d is not null).Select(d => d!.Value).ToList();
            r.Measure($"{name}: samples with no answer", missed)
                .Measure($"{name}: clock difference ms (min, max)", drift.Count == 0 ? "none" : $"{drift.Min()}, {drift.Max()}");
        }
        var memory = samples.Select(s => long.TryParse(S(s, "vmmemMb"), out var m) ? m : (long?)null).Where(m => m is not null).Select(m => m!.Value).ToList();
        r.Measure("VM memory MB (min, max)", memory.Count == 0 ? "not readable by the service" : $"{memory.Min()}, {memory.Max()}")
            .Measure("session generations", $"{S(samples[0], "generation")} to {S(samples[^1], "generation")}");
        r.Measured();
    }
}
