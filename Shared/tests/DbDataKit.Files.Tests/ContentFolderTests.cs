using System.Security.Cryptography;

namespace DbDataKit.Files.Tests;

/// <summary>A folder of objects by hash, and folders whose files are hard links to them: a content two folders carry is on disk once.</summary>
public sealed class ContentFolderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dbdatakit-content-" + Guid.NewGuid().ToString("N"));

    public ContentFolderTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a temporary folder */ }
    }

    private string Write(string relative, byte[] content)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    private static byte[] Native(int size, byte seed)
    {
        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static string Sha(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    [Fact]
    public void Two_folders_that_carry_the_same_large_file_keep_it_once_and_each_reads_it_at_its_own_path()
    {
        var native = Native(2 * 1024 * 1024, 1);
        Write("one/bin/libduckdb.so", native);
        Write("one/bin/Orders.dll", [1, 2, 3]);
        Write("two/bin/libduckdb.so", native);
        Write("two/bin/Refunds.dll", [4, 5, 6]);
        var objects = new ContentFolder(Path.Combine(_root, ".objects"));

        var first = objects.Keep(Path.Combine(_root, "one"));
        var second = objects.Keep(Path.Combine(_root, "two"));

        Assert.Equal(new ContentKept(2, 2, 2, 0), first);
        Assert.Equal(new ContentKept(2, 2, 1, native.Length), second);
        Assert.Equal(3, objects.Hashes().Count);
        Assert.Contains(Sha(native), objects.Hashes());
        Assert.Equal(native, File.ReadAllBytes(Path.Combine(_root, "one/bin/libduckdb.so")));
        Assert.Equal(native, File.ReadAllBytes(Path.Combine(_root, "two/bin/libduckdb.so")));

        // the two paths and the object are one file: what is written through one name is read through the others
        File.AppendAllText(Path.Combine(_root, "two/bin/libduckdb.so"), "!");
        Assert.Equal(native.Length + 1, new FileInfo(Path.Combine(_root, "one/bin/libduckdb.so")).Length);
        Assert.Equal(native.Length + 1, new FileInfo(objects.ObjectPath(Sha(native))).Length);
    }

    [Fact]
    public void A_folder_kept_again_changes_nothing_and_leaves_no_temporary_name()
    {
        Write("one/a.txt", [1]);
        var objects = new ContentFolder(Path.Combine(_root, ".objects"));
        objects.Keep(Path.Combine(_root, "one"));

        var again = objects.Keep(Path.Combine(_root, "one"));

        Assert.Equal((1, 1, 0), (again.Files, again.Linked, again.Stored));
        Assert.Equal(["a.txt"], Directory.EnumerateFiles(Path.Combine(_root, "one")).Select(Path.GetFileName));
        Assert.Equal([1], File.ReadAllBytes(Path.Combine(_root, "one/a.txt")));
    }

    [Fact]
    public void Where_the_system_refuses_a_link_each_folder_keeps_its_copy_and_reads_the_same()
    {
        var native = Native(64 * 1024, 2);
        Write("one/libduckdb.so", native);
        Write("two/libduckdb.so", native);
        var objects = new ContentFolder(Path.Combine(_root, ".objects"), (_, _) => false);

        var first = objects.Keep(Path.Combine(_root, "one"));
        var second = objects.Keep(Path.Combine(_root, "two"));

        Assert.Equal(new ContentKept(1, 0, 1, 0), first);
        Assert.Equal(new ContentKept(1, 0, 0, 0), second);
        Assert.Equal(native, File.ReadAllBytes(Path.Combine(_root, "one/libduckdb.so")));
        Assert.Equal(native, File.ReadAllBytes(Path.Combine(_root, "two/libduckdb.so")));
        Assert.DoesNotContain(Directory.EnumerateFiles(Path.Combine(_root, "two")), f => f.Contains(".link-", StringComparison.Ordinal));
    }

    [Fact]
    public void A_file_adopted_for_a_hash_kept_before_is_removed_and_the_object_stays()
    {
        var content = Native(1000, 3);
        var objects = new ContentFolder(Path.Combine(_root, ".objects"));
        var first = objects.Adopt(Write("tmp/1.part", content), Sha(content));

        var second = objects.Adopt(Write("tmp/2.part", content), Sha(content));

        Assert.Equal(first, second);
        Assert.Equal(content, File.ReadAllBytes(first));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_root, "tmp")));
        Assert.Throws<ArgumentException>(() => objects.ObjectPath("not-a-hash"));
    }
}
