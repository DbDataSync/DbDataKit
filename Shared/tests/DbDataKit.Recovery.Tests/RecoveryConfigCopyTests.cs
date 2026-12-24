using DbDataKit.Config.Git;

namespace DbDataKit.Recovery.Tests;

/// <summary>A server's copy of its configuration folder in the central repository, as its recovery report names it: the commit it holds, or why that is not known.</summary>
public sealed class RecoveryConfigCopyTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("recovery-copy-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public void A_copy_the_console_has_not_sent_yet_names_no_commit_and_says_so()
    {
        var item = RecoveryConfigCopy.Of(new LocalConfigCopy(root, ["connections/"]), "its copy", [Path.Combine(root, "connections")]);

        Assert.Equal(RecoveryConfigKinds.ConfigCopy, item.Kind);
        Assert.Null(item.Commit);
        Assert.Contains("has not sent it yet", item.Note);
    }

    [Fact]
    public void A_copy_names_the_central_commit_it_holds()
    {
        var copy = new LocalConfigCopy(root, ["connections/"]);
        var folder = new Dictionary<string, string> { ["connections/crm.yaml"] = "kind: postgres\n" };
        copy.Apply("a1b2c3d4e5", LocalConfigCopy.Digest(folder), copy.Status().LocalDigest, folder, "console");

        var item = RecoveryConfigCopy.Of(copy, "its copy", [Path.Combine(root, "connections")]);

        Assert.Equal("a1b2c3d4e5", item.Commit);
        Assert.Null(item.Note);
    }

    [Fact]
    public void A_manifest_that_does_not_read_is_named_in_the_note()
    {
        File.WriteAllText(Path.Combine(root, LocalConfigCopy.ManifestName), "not json");

        var item = RecoveryConfigCopy.Of(new LocalConfigCopy(root, ["connections/"]), "its copy", [root]);

        Assert.Null(item.Commit);
        Assert.Contains(LocalConfigCopy.ManifestName, item.Note);
    }
}
