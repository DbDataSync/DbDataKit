using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace DbDataKit.Testing;

/// <summary>
/// Gives each test run on Linux a temp folder of its own and removes it when the test process ends, so that whatever a test, or the code under test, leaves in the temp folder does not stay on the machine.
/// Compiled into every test project (the root <c>Directory.Build.props</c>); child processes inherit <c>TMPDIR</c>, so their files are in the same folder.
/// Design: docs/testing-environment.md#temp-files-of-a-test-run
/// </summary>
internal static class TestTempRoot
{
    /// <summary>The start of a run folder's name; the process id follows. Nothing else does, because a Unix socket path under the temp folder is limited to about 100 characters.</summary>
    internal const string Prefix = "dkt-";

    /// <summary>A folder of a dead process is swept only after this long without a change: a process id from another container that shares the temp folder reads as dead here.</summary>
    internal static readonly TimeSpan SweepAge = TimeSpan.FromMinutes(30);

    /// <summary>The folder this run's temp files go in; empty where the temp folder is left as it is (not Linux).</summary>
    internal static string Folder { get; private set; } = "";

#pragma warning disable CA2255 // meant for a test assembly: it has to run before any test or fixture asks for the temp folder
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Initialize()
    {
        // on Windows and macOS the temp folder's path is already long, and one more folder takes some tests' socket paths over the limit
        if (!OperatingSystem.IsLinux()) return;

        var parent = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
        // a process a test run started (the test platform's retry runs the tests in a child of the same program) is in that run's folder already
        if (Owner(parent) is { } owner && Running(owner))
        {
            Folder = parent;
            return;
        }

        Sweep(parent);

        Folder = Path.Combine(parent, Prefix + Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        Directory.CreateDirectory(Folder);
        Environment.SetEnvironmentVariable("TMPDIR", Folder);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RemoveAtExit(Folder);
    }

    // the process a run folder is for; null when the folder is no run folder
    private static int? Owner(string folder)
    {
        var name = Path.GetFileName(folder);
        return name.StartsWith(Prefix, StringComparison.Ordinal) && int.TryParse(name[Prefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
    }

    // VSTest kills its test host 100 ms after the run ends, which is less than a large folder takes, so a shell that outlives this process removes it
    private static void RemoveAtExit(string folder)
    {
        try
        {
            // the redirection lets go of this process's output, which `dotnet test` reads to its end
            var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
            foreach (var argument in new[] { "-c", "exec >/dev/null 2>&1 </dev/null; chmod -R u+rwX \"$0\"; rm -rf \"$0\"", folder }) start.ArgumentList.Add(argument);
            using var remover = Process.Start(start);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Report(folder, ex);
            Remove(folder);
        }
    }

    /// <summary>Removes the run folders in <paramref name="parent"/> that a process left because it was killed.</summary>
    internal static void Sweep(string parent)
    {
        string[] folders;
        try { folders = Directory.GetDirectories(parent, Prefix + "*"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Report(parent, ex); return; }

        foreach (var folder in folders)
        {
            if (Owner(folder) is not { } id || Running(id)) continue;
            if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(folder) < SweepAge) continue;
            Remove(folder);
        }
    }

    /// <summary>Removes a folder and everything in it, read-only folders and files included. What cannot be removed is reported and left; nothing is thrown.</summary>
    internal static void Remove(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            MakeWritable(new DirectoryInfo(folder));
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Report(folder, ex); }
    }

    private static void MakeWritable(DirectoryInfo folder)
    {
        // a link is removed as a link: what it points at is not this run's
        if (folder.LinkTarget is not null) return;
        try
        {
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder.FullName, File.GetUnixFileMode(folder.FullName) | UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            foreach (var child in folder.EnumerateDirectories()) MakeWritable(child);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Report(folder.FullName, ex); }
    }

    private static bool Running(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return true;
        }
        catch (ArgumentException) { return false; }
    }

    private static void Report(string folder, Exception ex) => Console.Error.WriteLine($"The temp folder {folder} was not fully removed: {ex.Message}");
}
