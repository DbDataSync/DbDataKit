namespace DbDataKit.SampleData.Tests;

/// <summary>A project folder under the temp directory, deleted when disposed.</summary>
internal sealed class TempProject : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "sampledata-" + Guid.NewGuid().ToString("N"));

    public TempProject() => Directory.CreateDirectory(Root);

    public TempProject Put(string relative, string text)
    {
        var path = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return this;
    }

    public void Dispose()
    {
        if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
    }
}
