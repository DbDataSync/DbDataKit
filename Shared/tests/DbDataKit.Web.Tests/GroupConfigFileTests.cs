using DbDataKit.Config.Git;
using DbDataKit.Web.Trust;

namespace DbDataKit.Web.Tests;

/// <summary>A group's settings file in a server's copy of the console's configuration: read strictly, written with its comments kept, and each change recorded with its author.</summary>
public sealed class GroupConfigFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ddk-group-config").FullName;
    private static readonly GitAuthor Ana = new("Ana", "ana@server.console.invalid");

    private static readonly IReadOnlyDictionary<string, GroupConfigKind> Keys = new Dictionary<string, GroupConfigKind>
    {
        ["channels"] = GroupConfigKind.List,
        ["require_signatures"] = GroupConfigKind.Flag,
    };

    private GroupConfigFile Open() => new(new LocalConfigCopy(_folder, ["connections/", "group.yaml"]), "group.yaml", "group/1", Keys);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void An_absent_file_holds_every_default()
    {
        var file = Open();

        Assert.False(file.Flag("require_signatures"));
        Assert.Null(file.List("channels"));
        Assert.Empty(file.Read());
    }

    [Fact]
    public void A_change_is_written_keeping_the_comments_and_recorded_in_the_copy_in_its_authors_name()
    {
        File.WriteAllText(Path.Combine(_folder, "group.yaml"), "schema: group/1\n# the channels this group serves\nchannels: [prod]\n");
        var file = Open();

        file.SetFlag("require_signatures", true, "Require signed versions", Ana);
        file.SetList("channels", ["prod", "test"], "Serve test too", Ana);

        Assert.True(file.Flag("require_signatures"));
        Assert.Equal(["prod", "test"], file.List("channels"));
        Assert.Contains("# the channels this group serves", File.ReadAllText(file.FilePath));
        var recorded = new LocalConfigCopy(_folder, ["connections/", "group.yaml"]).Recorded();
        Assert.Equal(["Require signed versions", "Serve test too"], recorded.Select(c => c.Message));
        Assert.All(recorded, c => Assert.Equal("Ana", c.AuthorName));
        Assert.All(recorded, c => Assert.Equal(["group.yaml"], c.Paths));
    }

    [Fact]
    public void Setting_the_value_the_file_holds_records_nothing_and_a_list_set_to_null_leaves_the_file()
    {
        var file = Open();
        file.SetFlag("require_signatures", false, "Nothing", Ana);
        Assert.False(File.Exists(file.FilePath));

        file.SetList("channels", [], "No channel", Ana);
        Assert.Equal([], file.List("channels"));
        file.SetList("channels", null, "Default channels", Ana);
        Assert.Null(file.List("channels"));
        Assert.Equal(["No channel", "Default channels"], new LocalConfigCopy(_folder, ["group.yaml"]).Recorded().Select(c => c.Message));
    }

    [Theory]
    [InlineData("channels: [prod]\n", "starts with `schema: group/1`")]
    [InlineData("schema: group/2\n", "line 1 names 'group/2'")]
    [InlineData("schema: group/1\nchanels: [prod]\n", "line 2 names 'chanels', which group/1 does not have")]
    [InlineData("schema: group/1\nrequire_signatures: yes\n", "'require_signatures' (line 2) is true or false")]
    [InlineData("schema: group/1\nchannels: prod\n", "'channels' (line 2) is a list")]
    public void A_file_that_does_not_read_fails_naming_the_file_and_the_line(string text, string expected)
    {
        File.WriteAllText(Path.Combine(_folder, "group.yaml"), text);

        var ex = Assert.Throws<GroupConfigException>(() => Open().Read());

        Assert.Contains("group.yaml", ex.Message);
        Assert.Contains(expected, ex.Message);
        Assert.Equal(ex.Message, GroupConfigFile.Check(text, Path.Combine(_folder, "group.yaml"), "group/1", Keys));
    }

    [Fact]
    public void A_file_outside_the_copys_roots_and_a_key_of_another_kind_are_refused()
    {
        Assert.Throws<ArgumentException>(() => new GroupConfigFile(new LocalConfigCopy(_folder, ["connections/"]), "group.yaml", "group/1", Keys));
        Assert.Throws<ArgumentException>(() => Open().Flag("channels"));
    }
}
