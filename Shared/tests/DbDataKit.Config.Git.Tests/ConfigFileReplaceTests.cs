using System.Text;
using Xunit;

namespace DbDataKit.Config.Git.Tests;

/// <summary>A file of the configuration folder is replaced while a running server reads it (the Gateway's folder watcher reloads, a management call reads server.yaml).</summary>
public sealed class ConfigFileReplaceTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("dbgateway-replace-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(folder, true); }
        catch (IOException) { }
    }

    [Fact]
    public async Task A_file_held_open_by_a_reader_is_replaced_once_the_reader_lets_go()
    {
        var target = Path.Combine(folder, "server.yaml");
        File.WriteAllText(target, "schemaVersion: 1\n");
        var temporary = target + ".tmp-1";
        File.WriteAllText(temporary, "schemaVersion: 2\n");

        // a reader as the configuration folder's watcher opens a file: every share flag there is; on Windows a plain move over it still fails while it is open
        var reader = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var replacing = Task.Run(() => ConfigFileReplace.Replace(temporary, target));
        // on purpose: the replace meets the open reader first and tries again; the test passes whether it does or not
        await Task.Delay(100);
        await reader.DisposeAsync();
        await replacing.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("schemaVersion: 2\n", File.ReadAllText(target, Encoding.UTF8));
        Assert.False(File.Exists(temporary));
    }

    [Fact]
    public void A_replace_that_cannot_happen_fails_with_the_error_it_met()
    {
        var target = Path.Combine(folder, "server.yaml");
        File.WriteAllText(target, "schemaVersion: 1\n");
        Assert.Throws<FileNotFoundException>(() => ConfigFileReplace.Replace(Path.Combine(folder, "missing.tmp"), target));
        Assert.Equal("schemaVersion: 1\n", File.ReadAllText(target));
    }
}
