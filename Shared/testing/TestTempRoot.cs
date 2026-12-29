using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace DbDataKit.Testing;

/// <summary>
/// Gives each test process a temp folder of its own and removes it when the process ends, so that whatever a test, or the code under test, leaves in the temp folder does not stay on the machine.
/// Compiled into every test project (the root <c>Directory.Build.props</c>); child processes inherit the variables, so their files are in the same folder.
/// Design: docs/testing-environment.md#temp-files-of-a-test-run
/// </summary>
internal static class TestTempRoot
{
    /// <summary>The start of a run folder's name; the process id follows. It is short because Unix socket paths under the temp folder are limited to about 100 characters.</summary>
    internal const string Prefix = "dkt-";

    /// <summary>A folder of a dead process is swept only after this long without a change: a process id from another container that shares the temp folder reads as dead here.</summary>
    internal static readonly TimeSpan SweepAge = TimeSpan.FromMinutes(30);

    /// <summary>The folder this process's temp files go in.</summary>
    internal static string Folder { get; private set; } = "";

#pragma warning disable CA2255 // meant for a test assembly: it has to run before any test or fixture asks for the temp folder
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Initialize()
    {
        var parent = Path.GetTempPath();
        Sweep(parent);

        Folder = Directory.CreateTempSubdirectory(Prefix + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "-").FullName;
        if (OperatingSystem.IsWindows())
        {
            Environment.SetEnvironmentVariable("TMP", Folder);
            Environment.SetEnvironmentVariable("TEMP", Folder);
        }
        else
        {
            // readable by others, as a folder a test makes in /tmp is: some tests run a child as another account
            File.SetUnixFileMode(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            Environment.SetEnvironmentVariable("TMPDIR", Folder);
        }

        AppDomain.CurrentDomain.ProcessExit += (_, _) => RemoveAtExit(Folder);
    }

    // VSTest kills its test host 100 ms after the run ends, which is less than a large folder takes, so on Unix a shell that outlives this process removes it
    private static void RemoveAtExit(string folder)
    {
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                // the redirection lets go of this process's output, which `dotnet test` reads to its end
                var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
                foreach (var argument in new[] { "-c", "exec >/dev/null 2>&1 </dev/null; chmod -R u+rwX \"$0\"; rm -rf \"$0\"", folder }) start.ArgumentList.Add(argument);
                using var remover = Process.Start(start);
                return;
            }
            catch (System.ComponentModel.Win32Exception ex) { Report(folder, ex); }
        }

        Remove(folder);
    }

    /// <summary>Removes the run folders in <paramref name="parent"/> that a process left because it was killed.</summary>
    internal static void Sweep(string parent)
    {
        string[] folders;
        try { folders = Directory.GetDirectories(parent, Prefix + "*"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Report(parent, ex); return; }

        foreach (var folder in folders)
        {
            var name = Path.GetFileName(folder)[Prefix.Length..];
            var dash = name.IndexOf('-');
            if (dash < 1 || !int.TryParse(name[..dash], NumberStyles.None, CultureInfo.InvariantCulture, out var id) || Running(id)) continue;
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
            foreach (var entry in folder.EnumerateFileSystemInfos())
            {
                if (entry is DirectoryInfo child) MakeWritable(child);
                else if (OperatingSystem.IsWindows() && entry.LinkTarget is null && entry.Attributes.HasFlag(FileAttributes.ReadOnly)) entry.Attributes &= ~FileAttributes.ReadOnly;
            }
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
