using System.Diagnostics;
using System.Text.Json.Nodes;

namespace DbDataKit.Containers.Spike.Probe;

/// <summary>Folders as a container sees them: small-file speed, the owner and mode inside, and a marker file that shows whether data was kept.</summary>
internal static class Files
{
    /// <summary>Writes, reads, lists and removes <c>--count</c> files of <c>--size</c> bytes in a new folder under <c>--dir</c>, timing each step.</summary>
    public static JsonObject Bench(Options options)
    {
        var dir = options.Require("dir");
        var count = options.Int("count", 1000);
        var size = options.Int("size", 1024);
        var result = Describe(dir);
        var folder = Path.Combine(dir, "spike-bench-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var data = new byte[size];
            Random.Shared.NextBytes(data);
            var watch = Stopwatch.StartNew();
            Directory.CreateDirectory(folder);
            for (var i = 0; i < count; i++) File.WriteAllBytes(Path.Combine(folder, $"f{i}.bin"), data);
            result["writeMs"] = watch.ElapsedMilliseconds;
            watch.Restart();
            long read = 0;
            for (var i = 0; i < count; i++) read += File.ReadAllBytes(Path.Combine(folder, $"f{i}.bin")).Length;
            result["readMs"] = watch.ElapsedMilliseconds;
            watch.Restart();
            result["listed"] = Directory.GetFiles(folder).Length;
            result["listMs"] = watch.ElapsedMilliseconds;
            watch.Restart();
            Directory.Delete(folder, recursive: true);
            result["deleteMs"] = watch.ElapsedMilliseconds;
            result["files"] = count;
            result["bytes"] = size;
            result["ok"] = read == (long)count * size;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            result["ok"] = false;
            result["error"] = Output.Error(e);
        }
        return result;
    }

    /// <summary>With <c>--write TEXT</c>, writes the marker file in <c>--dir</c>; with <c>--read</c>, reads it back. Either way, describes the folder.</summary>
    public static JsonObject Marker(Options options)
    {
        var dir = options.Require("dir");
        var file = Path.Combine(dir, "spike-marker.txt");
        var result = Describe(dir);
        try
        {
            if (options.Get("write") is { } text)
            {
                File.WriteAllText(file, text);
                result["wrote"] = text;
            }
            result["exists"] = File.Exists(file);
            if (File.Exists(file))
            {
                result["text"] = File.ReadAllText(file);
                result["file"] = Stat(file);
            }
            result["ok"] = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            result["ok"] = false;
            result["error"] = Output.Error(e);
        }
        return result;
    }

    /// <summary>A folder's owner, group and mode as the container sees them, and the file system it is on.</summary>
    internal static JsonObject Describe(string dir)
    {
        var mount = Inspect.Mounts().Select(m => m.Split(' ')).Where(m => dir == m[0] || dir.StartsWith(m[0].TrimEnd('/') + "/", StringComparison.Ordinal))
            .OrderByDescending(m => m[0].Length).FirstOrDefault();
        return new JsonObject
        {
            ["dir"] = dir,
            ["stat"] = Stat(dir),
            ["mount"] = mount is null ? "(not found)" : string.Join(" ", mount),
        };
    }

    private static string Stat(string path)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("stat", ["-c", "owner %u:%g mode %a type %F", path]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit();
            return output.Trim();
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            return "stat is not in the image: " + e.Message;
        }
    }
}
