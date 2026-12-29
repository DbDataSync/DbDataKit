using System.Globalization;
using Xunit;

namespace DbDataKit.Testing.Ports.Tests;

public sealed class TestTempRootTests
{
    [Fact]
    public void The_temp_folder_of_a_test_is_inside_this_processs_own()
    {
        Assert.Equal(TestTempRoot.Folder, Path.TrimEndingDirectorySeparator(Path.GetTempPath()));
        Assert.StartsWith(TestTempRoot.Prefix + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "-", Path.GetFileName(TestTempRoot.Folder), StringComparison.Ordinal);
    }

    [Fact]
    public void Removing_takes_read_only_folders_and_leaves_what_a_link_points_at()
    {
        var outside = Directory.CreateTempSubdirectory("outside-").FullName;
        File.WriteAllText(Path.Combine(outside, "kept.txt"), "kept");
        var folder = Directory.CreateTempSubdirectory("removed-").FullName;
        var inner = Directory.CreateDirectory(Path.Combine(folder, "inner")).FullName;
        var file = Path.Combine(inner, "read-only.txt");
        File.WriteAllText(file, "x");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(Path.Combine(folder, "link"), outside);
            File.SetUnixFileMode(inner, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        TestTempRoot.Remove(folder);

        Assert.False(Directory.Exists(folder));
        Assert.True(File.Exists(Path.Combine(outside, "kept.txt")));
    }

    [Fact]
    public void Sweeping_removes_only_old_folders_of_processes_that_are_gone()
    {
        var parent = Directory.CreateTempSubdirectory("sweep-").FullName;
        string Run(int process, TimeSpan age)
        {
            var folder = Directory.CreateDirectory(Path.Combine(parent, TestTempRoot.Prefix + process.ToString(CultureInfo.InvariantCulture) + "-abc")).FullName;
            Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow - age);
            return folder;
        }

        var old = TestTempRoot.SweepAge + TimeSpan.FromMinutes(1);
        var gone = Run(int.MaxValue, old);
        var justGone = Run(int.MaxValue - 1, TimeSpan.Zero);
        var running = Run(Environment.ProcessId, old);

        TestTempRoot.Sweep(parent);

        Assert.False(Directory.Exists(gone));
        Assert.True(Directory.Exists(justGone));
        Assert.True(Directory.Exists(running));
    }
}
