namespace DbDataKit.Host.Tests;

/// <summary>The checks of a service's host folder before the host mounts it.</summary>
public sealed class HostFolderTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("host-folders-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private static long Me => HostFolders.OwnUid();

    [Fact]
    public void A_missing_host_folder_is_made_for_the_service_s_account_and_closed_to_others()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var folder = Path.Combine(root, "etc", "runner");

        HostFolders.Prepare(folder, Me, HostFolders.Stat(root).Gid);

        var (kind, uid, _, mode) = HostFolders.Stat(folder);
        Assert.Equal(HostFolders.EntryKind.Folder, kind);
        Assert.Equal(Me, uid);
        Assert.Equal(0x1C0, mode);
        Assert.Null(HostFolders.Check(folder, "runner", Me, Me));
    }

    [Fact]
    public void A_host_folder_others_can_reach_or_another_account_owns_is_refused_with_the_fix()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var folder = Path.Combine(root, "runner");
        Directory.CreateDirectory(folder);

        File.SetUnixFileMode(folder, (UnixFileMode)0x1FF);
        Assert.Equal($"The runner's host folder {folder} has mode 0777, which lets other accounts write in it; it holds the runner's settings and must be " +
            $"closed to them. Fix: chmod 0700 {folder}", HostFolders.Check(folder, "runner", Me, Me));

        File.SetUnixFileMode(folder, (UnixFileMode)0x1C4);
        Assert.Contains("has mode 0704, which lets other accounts read it", HostFolders.Check(folder, "runner", Me, Me));

        File.SetUnixFileMode(folder, (UnixFileMode)0x1E8);
        Assert.Null(HostFolders.Check(folder, "runner", Me, Me));

        var other = Me + 1;
        Assert.Contains($"belongs to the account {Me}, and the runner runs as {other} (its image's user)", HostFolders.Check(folder, "runner", other, other));
        Assert.Contains($"Fix: chown {other}:{other} {folder} && chmod 0700 {folder}", HostFolders.Check(folder, "runner", other, other));
    }

    [Fact]
    public void A_link_in_place_of_the_host_folder_or_a_parent_others_can_write_is_refused()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var target = Directory.CreateDirectory(Path.Combine(root, "elsewhere")).FullName;
        File.SetUnixFileMode(target, (UnixFileMode)0x1C0);
        var folder = Path.Combine(root, "runner");
        Directory.CreateSymbolicLink(folder, target);
        Assert.Contains("is not a folder (a link is not taken)", HostFolders.Check(folder, "runner", Me, Me));

        File.SetUnixFileMode(root, (UnixFileMode)0x1FF);
        Assert.Contains("lets other accounts write in it; it must not. Fix: chmod go-w", HostFolders.Check(folder, "runner", Me, Me));
    }

    [Theory]
    [InlineData("10103:10103", 10103L, 10103L)]
    [InlineData("10103", 10103L, 10103L)]
    [InlineData("10103:20000", 10103L, 20000L)]
    public void An_image_s_numbered_account_is_what_the_service_runs_as(string user, long uid, long gid) =>
        Assert.Equal((uid, gid), HostFolders.ImageAccount(user));

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("0:0")]
    [InlineData("root")]
    [InlineData("dbdatakit-runner")]
    public void An_image_that_runs_as_root_or_names_its_account_is_not_run(string user) => Assert.Null(HostFolders.ImageAccount(user));
}
