using DbDataKit.Web.Trust;
using Xunit;

namespace DbDataKit.Web.Tests;

/// <summary>The settings file of a server without a state database: values read back, a change is made only over the value it expects, and a file that is not the format is refused naming it.</summary>
public sealed class FileServerSettingsTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("server-settings-");

    public void Dispose() => _folder.Delete(recursive: true);

    private string FilePath => Path.Combine(_folder.FullName, FileServerSettings.FileName);

    [Fact]
    public void A_value_reads_back_and_changes_only_over_the_value_it_expects()
    {
        var settings = new FileServerSettings(FilePath);
        Assert.Null(settings.Get("joined-console:c1"));
        Assert.Equal("a", settings.Put("joined-console:c1", "a"));
        Assert.Equal("a", settings.Put("joined-console:c1", "b", expected: "other"));
        Assert.Equal("c", settings.Put("joined-console:c1", "c", expected: "a"));
        Assert.Equal("c", new FileServerSettings(FilePath).Get("joined-console:c1"));
        Assert.False(File.Exists(FilePath + ".tmp"));
        Assert.Contains("\"schema\": \"server-settings/1\"", File.ReadAllText(FilePath));
    }

    [Theory]
    [InlineData("[1, 2]")]
    [InlineData("{\"a\": 1}")]
    [InlineData("{ not json")]
    [InlineData("{\"schema\": \"server-settings/9\"}")]
    public void A_file_that_is_not_an_object_of_text_values_is_refused_naming_it(string text)
    {
        File.WriteAllText(FilePath, text);
        var refused = Assert.Throws<InvalidDataException>(() => new FileServerSettings(FilePath).Get("x"));
        Assert.Contains(FilePath, refused.Message);
        Assert.Equal(text, File.ReadAllText(FilePath));
    }
}
