using System.Text.Json.Nodes;
using Xunit;

namespace DbDataKit.Config.Git.Tests;

/// <summary>A server's local copy of its configuration folder in the console's configuration repository: what it takes, what it refuses, and what it reports changed on the server.</summary>
public sealed class LocalConfigCopyTests : IDisposable
{
    private const string Commit1 = "1111111111111111111111111111111111111111";
    private const string Commit2 = "2222222222222222222222222222222222222222";
    private static readonly GitAuthor Ada = new("Ada Admin", "ada@console");

    private readonly string folder = Directory.CreateTempSubdirectory("dbdata-copy-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(folder, true); }
        catch (IOException) { }
    }

    private string Write(string relative, string text)
    {
        var path = Path.Combine(folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static Dictionary<string, string> Sent(params (string Path, string Text)[] files) => files.ToDictionary(f => f.Path, f => f.Text, StringComparer.Ordinal);

    [Fact]
    public void A_server_that_never_received_a_copy_reports_its_own_files_as_changes_made_by_hand()
    {
        Write("server.yaml", "schemaVersion: 2\n");
        Write("connections/erp.yaml", "name: erp\n");
        Write(".git/config", "[core]\n");                          // a repository of its own is never part of the copy
        Write("connections/erp.yaml.tmp-1234abcd", "half");       // nor a file being written beside its target
        var copy = new LocalConfigCopy(folder, [""]);

        var status = copy.Status();

        Assert.Null(status.Held);
        Assert.Empty(status.Changes);
        Assert.Equal(["connections/erp.yaml", "server.yaml"], status.Unrecorded);
        Assert.Equal("name: erp\n", status.Changed["connections/erp.yaml"]);
        Assert.Equal(LocalConfigCopy.Digest(Sent(("server.yaml", "schemaVersion: 2\n"), ("connections/erp.yaml", "name: erp\n"))), status.LocalDigest);
    }

    [Fact]
    public void A_part_is_written_in_place_and_a_file_not_sent_is_removed()
    {
        Write("connections/old.yaml", "name: old\n");
        Write("server.yaml", "kept: outside the roots\n");
        var copy = new LocalConfigCopy(folder, ["connections/"]);
        var basis = copy.Status().LocalDigest;
        var sent = Sent(("connections/erp.yaml", "name: erp\n"));

        var held = copy.Apply(Commit1, LocalConfigCopy.Digest(sent), basis, sent, "console-a");

        Assert.Equal(Commit1, held.Commit);
        Assert.Equal("name: erp\n", File.ReadAllText(Path.Combine(folder, "connections", "erp.yaml")));
        Assert.False(File.Exists(Path.Combine(folder, "connections", "old.yaml")));
        Assert.True(File.Exists(Path.Combine(folder, "server.yaml")));           // the copy owns only its roots
        var status = copy.Status();
        Assert.Equal(held, status.Held);
        Assert.Empty(status.Unrecorded);
        Assert.Empty(status.Changes);

        // the manifest is the registered format and reads back after a restart
        var manifest = JsonNode.Parse(File.ReadAllText(copy.ManifestPath))!;
        Assert.Equal("config-copy/1", (string)manifest["format"]!);
        Assert.Equal(Commit1, new LocalConfigCopy(folder, ["connections/"]).Status().Held!.Commit);
    }

    [Fact]
    public void A_root_that_is_one_file_is_read_written_and_reported_as_that_file_alone()
    {
        // a runner's copy: a folder of connections and two files of their own (runner.yaml, bindings.yaml)
        Write("runner.yaml.bak", "schema: runner/2\n");          // a file whose name starts with a root's name is not that root
        Write("server.yaml", "kept: outside the roots\n");
        var copy = new LocalConfigCopy(folder, ["connections/", "runner.yaml", "bindings.yaml"]);
        Assert.Equal([], copy.Status().Unrecorded);
        Assert.False(copy.Manages("runner.yaml.bak"));

        var sent = Sent(("runner.yaml", "schema: runner/2\ngateways: [\"gateway/edge https://edge\"]\n"), ("connections/erp.yaml", "name: erp\n"));
        copy.Apply(Commit1, LocalConfigCopy.Digest(sent), copy.Status().LocalDigest, sent, "console-a");

        // the file the console sent is held as sent: nothing changed on the server, so the console takes no deletion of it
        var status = copy.Status();
        Assert.Empty(status.Unrecorded);
        Assert.Equal(LocalConfigCopy.Digest(sent), status.LocalDigest);
        Assert.Equal(sent, copy.Files());

        // an edit by hand of the file root is a change with its text, and a folder sent without it removes it
        Write("runner.yaml", "schema: runner/2\n");
        Assert.Equal(["runner.yaml"], copy.Status().Unrecorded);
        Assert.Equal("schema: runner/2\n", copy.Status().Changed["runner.yaml"]);
        var next = Sent(("connections/erp.yaml", "name: erp\n"));
        copy.Apply(Commit2, LocalConfigCopy.Digest(next), copy.Status().LocalDigest, next, "console-a");
        Assert.False(File.Exists(Path.Combine(folder, "runner.yaml")));
        Assert.True(File.Exists(Path.Combine(folder, "runner.yaml.bak")));
    }

    [Fact]
    public void A_change_the_server_records_is_reported_with_its_author_and_one_made_by_hand_without()
    {
        var copy = new LocalConfigCopy(folder, [""]);
        var sent = Sent(("server.yaml", "a: 1\n"), ("connections/erp.yaml", "name: erp\n"));
        copy.Apply(Commit1, LocalConfigCopy.Digest(sent), copy.Status().LocalDigest, sent, null);

        var erp = Write("connections/erp.yaml", "name: erp\nengine: sqlserver\n");
        Assert.NotNull(copy.CommitChanges([erp], "Change data source erp", Ada));
        var crm = Write("connections/crm.yaml", "name: crm\n");
        copy.CommitChanges([crm], "Add data source crm (first)", Ada);
        Write("connections/crm.yaml", "name: crm\nengine: postgres\n");
        copy.CommitChanges([crm], "Change data source crm", Ada);
        Write("server.yaml", "a: 2\n");                                         // by hand
        Assert.Null(copy.CommitChanges([Path.Combine(Path.GetTempPath(), "elsewhere.yaml")], "not ours", Ada));

        var status = copy.Status();

        Assert.Equal(Commit1, status.Held!.Commit);
        Assert.Collection(status.Changes,
            c => { Assert.Equal("Change data source erp", c.Message); Assert.Equal("Ada Admin", c.AuthorName); Assert.Equal(["connections/erp.yaml"], c.Paths); },
            c => { Assert.Equal("Change data source crm", c.Message); Assert.Equal(["connections/crm.yaml"], c.Paths); });   // the last change to a file speaks for it
        Assert.Equal(["server.yaml"], status.Unrecorded);
        Assert.Equal("a: 2\n", status.Changed["server.yaml"]);
    }

    [Fact]
    public void A_deleted_file_is_a_change_with_no_text()
    {
        var copy = new LocalConfigCopy(folder, [""]);
        var sent = Sent(("connections/erp.yaml", "name: erp\n"));
        copy.Apply(Commit1, LocalConfigCopy.Digest(sent), copy.Status().LocalDigest, sent, null);
        var erp = Path.Combine(folder, "connections", "erp.yaml");
        File.Delete(erp);
        copy.CommitChanges([erp], "Remove data source erp", Ada);

        var status = copy.Status();

        Assert.Equal(["connections/erp.yaml"], Assert.Single(status.Changes).Paths);
        Assert.True(status.Changed.ContainsKey("connections/erp.yaml"));
        Assert.Null(status.Changed["connections/erp.yaml"]);
    }

    [Fact]
    public void A_part_sent_over_files_changed_since_the_console_read_them_is_refused_and_nothing_is_written()
    {
        var copy = new LocalConfigCopy(folder, [""]);
        var first = Sent(("server.yaml", "a: 1\n"));
        copy.Apply(Commit1, LocalConfigCopy.Digest(first), copy.Status().LocalDigest, first, null);
        var basis = copy.Status().LocalDigest;
        Write("server.yaml", "a: 3\n");                                         // changed after the console read the copy

        var second = Sent(("server.yaml", "a: 2\n"));
        var refused = Assert.Throws<ConfigCopyException>(() => copy.Apply(Commit2, LocalConfigCopy.Digest(second), basis, second, null));

        Assert.Equal(409, refused.Status);
        Assert.Equal("a: 3\n", File.ReadAllText(Path.Combine(folder, "server.yaml")));
        Assert.Equal(Commit1, copy.Status().Held!.Commit);
    }

    [Theory]
    [InlineData("../server.yaml")]
    [InlineData("/etc/passwd")]
    [InlineData("connections\\erp.yaml")]
    [InlineData(".git/config")]
    [InlineData("C:/x.yaml")]
    [InlineData("server.yaml")]                                                   // outside the copy's root
    public void A_path_that_is_not_the_copys_is_refused(string path)
    {
        var copy = new LocalConfigCopy(folder, ["connections/"]);
        var sent = Sent((path, "x: 1\n"));

        var refused = Assert.Throws<ConfigCopyException>(() => copy.Apply(Commit1, LocalConfigCopy.Digest(sent), copy.Status().LocalDigest, sent, null));

        Assert.Equal(400, refused.Status);
        Assert.False(File.Exists(copy.ManifestPath));
    }

    [Fact]
    public void Files_that_are_not_the_digest_sent_and_a_check_that_fails_are_refused()
    {
        var copy = new LocalConfigCopy(folder, [""]);
        var sent = Sent(("server.yaml", "a: 1\n"));

        Assert.Equal(400, Assert.Throws<ConfigCopyException>(() => copy.Apply(Commit1, "sha256:00", copy.Status().LocalDigest, sent, null)).Status);
        var refused = Assert.Throws<ConfigCopyException>(() => copy.Apply(Commit1, LocalConfigCopy.Digest(sent), copy.Status().LocalDigest, sent, null, _ => "server.yaml: line 1: `a` is not a setting."));
        Assert.Equal(422, refused.Status);
        Assert.Contains("`a` is not a setting", refused.Message);
        Assert.False(File.Exists(Path.Combine(folder, "server.yaml")));
    }

    [Fact]
    public void A_manifest_of_another_format_is_refused_naming_the_file()
    {
        File.WriteAllText(Path.Combine(folder, LocalConfigCopy.ManifestName), """{"format": "config-copy/9"}""");
        var copy = new LocalConfigCopy(folder, [""]);

        var refused = Assert.Throws<ConfigCopyException>(() => copy.Status());

        Assert.Contains(LocalConfigCopy.ManifestName, refused.Message);
        Assert.Contains("config-copy/9", refused.Message);
    }

    [Fact]
    public void The_calls_read_and_put_a_part_as_json()
    {
        var copy = new LocalConfigCopy(folder, [""]);
        Write("server.yaml", "a: 1\n");
        var (readStatus, read) = ConfigCopyApi.Handle(copy, "GET", null);
        Assert.Equal(200, readStatus);
        Assert.Null(read["held"]);
        Assert.Equal("a: 1\n", (string)read["files"]!["server.yaml"]!);

        var sent = Sent(("server.yaml", "a: 2\n"));
        ConfigCopyHeld? applied = null;
        var body = new JsonObject
        {
            ["commit"] = Commit2, ["digest"] = LocalConfigCopy.Digest(sent), ["basis"] = (string)read["local_digest"]!, ["from"] = "console-a",
            ["files"] = new JsonObject { ["server.yaml"] = "a: 2\n" },
        };
        var (putStatus, put) = ConfigCopyApi.Handle(copy, "PUT", body.ToJsonString(), applied: h => applied = h);

        Assert.Equal(200, putStatus);
        Assert.Equal(Commit2, (string)put["held"]!["commit"]!);
        Assert.Equal("console-a", (string)put["held"]!["from"]!);
        Assert.Equal(Commit2, applied!.Commit);
        Assert.Equal(400, ConfigCopyApi.Handle(copy, "PUT", "{}").Status);
        Assert.Equal(400, ConfigCopyApi.Handle(copy, "PUT", "not json").Status);
        Assert.Equal(405, ConfigCopyApi.Handle(copy, "DELETE", null).Status);
    }
}
