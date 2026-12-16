namespace DbDataKit.Kerberos.Tests;

public class MemoryBackedStorageTests
{
    private const string MountInfo = """
        22 1 8:1 / / rw,relatime shared:1 - ext4 /dev/sda1 rw
        25 22 0:21 / /dev/shm rw,nosuid,nodev shared:2 - tmpfs tmpfs rw
        26 22 0:22 / /run rw,nosuid shared:3 - tmpfs tmpfs rw,mode=755
        27 26 8:2 / /run/data rw,relatime shared:4 - ext4 /dev/sda2 rw
        28 22 0:23 / /mnt/with\040space rw - ramfs none rw
        """;

    private static string Write()
    {
        var file = Path.GetTempFileName();
        File.WriteAllText(file, MountInfo);
        return file;
    }

    [Theory]
    [InlineData("/dev/shm", "tmpfs")]
    [InlineData("/dev/shm/dbdatakit-kerberos-1", "tmpfs")]
    [InlineData("/run/user/1000", "tmpfs")]
    [InlineData("/run/data/keys", "ext4")]
    [InlineData("/var/lib/dbdatakit", "ext4")]
    [InlineData("/dev/shmother", "ext4")]
    [InlineData("/mnt/with space/x", "ramfs")]
    public void A_folder_is_on_the_mount_with_the_longest_matching_mount_point(string path, string type)
    {
        var file = Write();
        try
        {
            Assert.Equal(type, MemoryBackedStorage.FileSystemOf(path, file));
            Assert.Equal(type is "tmpfs" or "ramfs", MemoryBackedStorage.IsMemoryBacked(path, file));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Without_mountinfo_no_folder_counts_as_memory_backed() =>
        Assert.False(MemoryBackedStorage.IsMemoryBacked("/dev/shm", "/nonexistent/mountinfo"));
}
