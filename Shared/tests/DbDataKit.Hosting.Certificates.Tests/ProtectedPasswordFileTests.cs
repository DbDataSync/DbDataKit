using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DbDataKit.Hosting.Certificates.Tests;

public sealed class ProtectedPasswordFileTests
{
    // Windows restricts files to a named set of identities and refuses an empty one; elsewhere the list is ignored.
    private static readonly string[] Identities = ["CurrentUser", "SYSTEM", "Administrators"];

    [Fact]
    public void GetOrCreate_generates_once_and_reads_back()
    {
        using var dir = new TempDir();
        var store = new ProtectedPasswordFile(dir.File("x.pwd"), Identities);
        var calls = 0;

        var first = store.GetOrCreatePassword("pfx", () => { calls++; return "secret-1"; });
        var second = new ProtectedPasswordFile(dir.File("x.pwd"), Identities).GetOrCreatePassword("pfx", () => { calls++; return "other"; });

        Assert.Equal("secret-1", first);
        Assert.Equal("secret-1", second);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void File_written_under_other_format_identifiers_counts_as_missing()
    {
        using var dir = new TempDir();
        new ProtectedPasswordFile(dir.File("x.pwd"), Identities, "product-a-v1", "A").Write("secret");

        Assert.False(new ProtectedPasswordFile(dir.File("x.pwd"), Identities, "product-b-v1", "B").TryRead(out _));
        Assert.True(new ProtectedPasswordFile(dir.File("x.pwd"), Identities, "product-a-v1", "A").TryRead(out var back));
        Assert.Equal("secret", back);
    }

    [Fact]
    public void Password_is_not_in_the_clear_on_windows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "DPAPI is Windows-only; elsewhere the file is plain text with mode 0600.");
        using var dir = new TempDir();
        new ProtectedPasswordFile(dir.File("x.pwd"), Identities).Write("secret-value");
        Assert.DoesNotContain("secret-value", File.ReadAllText(dir.File("x.pwd")));
    }
}
