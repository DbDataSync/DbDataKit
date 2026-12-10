using System.IO.Compression;

namespace DbDataGateway.Tests.Hosting;

/// <summary>The engines the state verbs are tested on, and a search of the files they write for a secret.</summary>
internal static class StateVerbDatabases
{
    /// <summary>The engines the verbs are tested on (each a database of the test's own, <c>DbDataKit.Testing.State</c>); an engine whose server is not named skips its row.</summary>
    public static TheoryData<string> Engines => ["postgres", "mssql"];

    /// <summary>Every byte of every file under the directories (table files decompressed), as text, for a search for a secret.</summary>
    public static string EverythingUnder(params string[] directories)
    {
        var text = new System.Text.StringBuilder();
        foreach (var directory in directories.Where(Directory.Exists))
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                if (file.Contains("secrets", StringComparison.Ordinal)) continue;
                using var raw = File.OpenRead(file);
                var gzip = raw.Length > 2 && raw.ReadByte() == 0x1f && raw.ReadByte() == 0x8b;
                raw.Position = 0;
                using var stream = gzip ? new GZipStream(raw, CompressionMode.Decompress) : (Stream)raw;
                using var reader = new StreamReader(stream);
                text.Append(file).Append('\n').Append(reader.ReadToEnd()).Append('\n');
            }
        }

        return text.ToString();
    }
}
