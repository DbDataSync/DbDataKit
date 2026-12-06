using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;

namespace DbDataKit.Containers.Spike.Probe;

/// <summary>
/// What a process in the container is and may do: its user and groups, its capabilities by name, <c>no_new_privs</c>, its seccomp mode and its
/// AppArmor label, whether it can write the image's root, make a user namespace or mount, the memory and processes its cgroup allows, its mounts,
/// and (with <c>--setuid</c>) every setuid or setgid file of the image.
/// </summary>
internal static class Inspect
{
    // The Linux capabilities by bit number (linux/capability.h), so a record names them rather than giving a mask.
    private static readonly string[] CapabilityNames =
    [
        "CHOWN", "DAC_OVERRIDE", "DAC_READ_SEARCH", "FOWNER", "FSETID", "KILL", "SETGID", "SETUID", "SETPCAP", "LINUX_IMMUTABLE",
        "NET_BIND_SERVICE", "NET_BROADCAST", "NET_ADMIN", "NET_RAW", "IPC_LOCK", "IPC_OWNER", "SYS_MODULE", "SYS_RAWIO", "SYS_CHROOT", "SYS_PTRACE",
        "SYS_PACCT", "SYS_ADMIN", "SYS_BOOT", "SYS_NICE", "SYS_RESOURCE", "SYS_TIME", "SYS_TTY_CONFIG", "MKNOD", "LEASE", "AUDIT_WRITE",
        "AUDIT_CONTROL", "SETFCAP", "MAC_OVERRIDE", "MAC_ADMIN", "SYSLOG", "WAKE_ALARM", "BLOCK_SUSPEND", "AUDIT_READ", "PERFMON", "BPF",
        "CHECKPOINT_RESTORE",
    ];

    // Folders a setuid search skips: the kernel's own file systems, and the volumes and host folders the spike mounts.
    private static readonly string[] SkipForSetuid = ["/proc", "/sys", "/dev", "/data", "/config", "/runs", "/shared", "/work", "/mnt", "/run"];

    public static JsonObject Run(Options options)
    {
        var status = ReadStatus();
        string Status(string name) => status.TryGetValue(name, out var value) ? value : "";
        var ids = Status("Uid").Split('\t', StringSplitOptions.RemoveEmptyEntries);
        var gids = Status("Gid").Split('\t', StringSplitOptions.RemoveEmptyEntries);
        var result = new JsonObject
        {
            ["uid"] = ids.Length > 1 ? ids[1] : Status("Uid"),
            ["gid"] = gids.Length > 1 ? gids[1] : Status("Gid"),
            ["groups"] = Status("Groups").Trim(),
            ["user"] = Environment.UserName,
            ["capEff"] = Capabilities(Status("CapEff")),
            ["capPrm"] = Capabilities(Status("CapPrm")),
            ["capBnd"] = Capabilities(Status("CapBnd")),
            ["capInh"] = Capabilities(Status("CapInh")),
            ["capAmb"] = Capabilities(Status("CapAmb")),
            ["noNewPrivs"] = Status("NoNewPrivs"),
            ["seccomp"] = Status("Seccomp") switch { "0" => "0 (none)", "1" => "1 (strict)", "2" => "2 (filter)", var other => other },
            ["seccompFilters"] = Status("Seccomp_filters"),
            ["apparmor"] = ReadFirst("/proc/self/attr/apparmor/current", "/proc/self/attr/current") ?? "(not readable)",
            ["kernel"] = ReadFirst("/proc/sys/kernel/osrelease") ?? "",
            ["hostname"] = Environment.MachineName,
            ["rootWritable"] = TryWrite("/spike-root-write-test"),
            ["etcWritable"] = TryWrite("/etc/spike-write-test"),
            ["tmpWritable"] = TryWrite("/tmp/spike-write-test"),
            ["memoryMax"] = ReadFirst("/sys/fs/cgroup/memory.max") ?? "(no cgroup v2 file)",
            ["pidsMax"] = ReadFirst("/sys/fs/cgroup/pids.max") ?? "(no cgroup v2 file)",
            ["cpus"] = Environment.ProcessorCount,
            ["memTotalKb"] = MemTotalKb(),
            ["unshareUserNamespace"] = Tool("unshare", "-U -r true"),
            ["mountTmpfs"] = Tool("mount", "-t tmpfs none /mnt"),
            ["proxy"] = Proxy(),
            ["utc"] = DateTimeOffset.UtcNow.ToString("O"),
            ["mounts"] = new JsonArray(Mounts().Select(m => (JsonNode)JsonValue.Create(m)!).ToArray()),
        };
        if (options.Flag("setuid"))
            result["setuidFiles"] = new JsonArray(SetuidFiles().Select(f => (JsonNode)JsonValue.Create(f)!).ToArray());
        return result;
    }

    internal static Dictionary<string, string> ReadStatus()
    {
        var status = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in File.ReadAllLines("/proc/self/status"))
        {
            var colon = line.IndexOf(':');
            if (colon > 0) status[line[..colon]] = line[(colon + 1)..].Trim();
        }
        return status;
    }

    /// <summary>The names of the capabilities set in a mask as /proc writes it (hexadecimal), or <c>none</c>.</summary>
    internal static string Capabilities(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return "(not given)";
        var mask = ulong.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        if (mask == 0) return "none";
        var names = new List<string>();
        for (var bit = 0; bit < 64; bit++)
            if ((mask & (1UL << bit)) != 0) names.Add(bit < CapabilityNames.Length ? CapabilityNames[bit] : $"bit{bit}");
        return string.Join(",", names);
    }

    private static string? ReadFirst(params string[] paths)
    {
        foreach (var path in paths)
        {
            try
            {
                if (File.Exists(path)) return File.ReadAllText(path).Trim('\0', '\n', ' ');
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return $"(not readable: {e.Message})";
            }
        }
        return null;
    }

    private static string TryWrite(string path)
    {
        try
        {
            File.WriteAllText(path, "spike");
            File.Delete(path);
            return "yes";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "no: " + e.Message;
        }
    }

    private static long MemTotalKb()
    {
        var line = File.ReadLines("/proc/meminfo").FirstOrDefault(l => l.StartsWith("MemTotal:", StringComparison.Ordinal));
        return line is null ? -1 : long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1], CultureInfo.InvariantCulture);
    }

    private static JsonObject Proxy()
    {
        var proxy = new JsonObject();
        foreach (var name in new[] { "HTTP_PROXY", "HTTPS_PROXY", "NO_PROXY", "http_proxy", "https_proxy", "no_proxy" })
            if (Environment.GetEnvironmentVariable(name) is { } value) proxy[name] = value;
        return proxy;
    }

    /// <summary>Each mount as "target type source options", from /proc/self/mounts.</summary>
    internal static IEnumerable<string> Mounts() =>
        File.ReadLines("/proc/self/mounts").Select(line => line.Split(' ')).Where(f => f.Length >= 4).Select(f => $"{f[1]} {f[2]} {f[0]} {f[3]}");

    /// <summary>Runs a program of the image and says whether it succeeded, with what it wrote; a missing program says so.</summary>
    internal static string Tool(string program, string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(10_000))
            {
                process.Kill(entireProcessTree: true);
                return "timed out";
            }
            var said = (output.Result + error.Result).Trim().ReplaceLineEndings(" ");
            return process.ExitCode == 0 ? "allowed" + (said.Length > 0 ? ": " + said : "") : $"refused (exit {process.ExitCode}): {said}";
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            return $"not run: {program} is not in the image ({e.Message})";
        }
    }

    private static IEnumerable<string> SetuidFiles()
    {
        var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var pending = new Stack<string>();
        pending.Push("/");
        while (pending.Count > 0)
        {
            var folder = pending.Pop();
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder, "*", options))
            {
                if (Directory.Exists(entry))
                {
                    if (!SkipForSetuid.Contains(entry, StringComparer.Ordinal)) pending.Push(entry);
                    continue;
                }
                UnixFileMode mode;
                try
                {
                    mode = File.GetUnixFileMode(entry);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
                if ((mode & (UnixFileMode.SetUser | UnixFileMode.SetGroup)) != 0)
                    yield return $"{entry} {((mode & UnixFileMode.SetUser) != 0 ? "setuid" : "")}{((mode & UnixFileMode.SetGroup) != 0 ? " setgid" : "")}".Trim();
            }
        }
    }
}
