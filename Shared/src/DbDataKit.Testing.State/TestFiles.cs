using System.IO.Compression;

namespace DbDataKit.Testing.State;

/// <summary>What a test reads back from the files a product wrote, to look for a secret that must not be there.</summary>
public static class TestFiles
{
    /// <summary>
    /// Every byte of every file under <paramref name="directories"/> (gzip files decompressed, as a snapshot's table files are), as text, each
    /// file preceded by its path. A file whose path contains <c>secrets</c> is left out: a product's secret store is where a secret belongs.
    /// </summary>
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
