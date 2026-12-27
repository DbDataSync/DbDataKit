using System.Formats.Tar;
using System.IO.Compression;
using System.Text;

namespace DbDataKit.Update.Tests;

/// <summary>An artifact's kind comes from its bytes where they tell one, and from its name where they do not; the names of every archive kind the updater unpacks are known.</summary>
public sealed class ManifestKindTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dbdatakit-kinds-" + Guid.NewGuid().ToString("N"));

    public ManifestKindTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a temporary folder */ }
    }

    [Theory]
    [InlineData("dbdatakit-gateway-1.4.0-win-x64.zip", "zip")]
    [InlineData("dbdatakit-gateway-1.4.0-linux-x64.tar.gz", "tarball")]
    [InlineData("dbdatakit-gateway-1.4.0-linux-x64.tgz", "tarball")]
    [InlineData("dbdatakit-gateway-1.4.0-linux-x64.tar", "tarball")]
    [InlineData("dbdatakit-gateway-1.4.0-linux-x64.tar.xz", "tarball")]
    [InlineData("dbdatakit-gateway-1.4.0-linux-x64.txz", "tarball")]
    [InlineData("dbdatakit-gateway-1.4.0-linux-x64.tar.zst", "tarball")]
    [InlineData("dbdatakit-gateway-1.4.0-linux-x64.tzst", "tarball")]
    [InlineData("dbdatakit-gateway_1.4.0_amd64.deb", "deb")]
    [InlineData("DbDataKit.Update.Tools.1.4.0.nupkg", "nupkg")]
    [InlineData("dbdatakit.mcpb", "mcpb")]
    [InlineData("sbom.json", "file")]
    public void The_name_tells_each_kind(string name, string kind) => Assert.Equal(kind, ManifestBuilder.InferKind(name));

    [Fact]
    public void The_bytes_tell_the_kind_of_a_file_whose_name_does_not()
    {
        var tar = Write("dbdatakit-gateway-linux-x64.bin", TarBytes());
        var zip = Write("dbdatakit-gateway-win-x64.bin", ZipBytes());
        var gzipNamedZip = Write("dbdatakit-gateway-linux-x64.zip", Gzip(TarBytes()));

        Assert.Equal(ArtifactKinds.Tarball, ManifestBuilder.InferKind(Path.GetFileName(tar), tar));
        Assert.Equal(ArtifactKinds.Zip, ManifestBuilder.InferKind(Path.GetFileName(zip), zip));
        Assert.Equal(ArtifactKinds.Tarball, ManifestBuilder.InferKind(Path.GetFileName(gzipNamedZip), gzipNamedZip));
    }

    [Fact]
    public void The_name_decides_where_the_bytes_cannot()
    {
        var nupkg = Write("DbDataKit.Update.Tools.1.4.0.nupkg", ZipBytes());
        var staticLibrary = Write("libdbdatakit.a", Encoding.ASCII.GetBytes("!<arch>\n"));
        var deb = Write("dbdatakit_1.4.0_amd64.deb", Encoding.ASCII.GetBytes("!<arch>\n"));
        var notAnArchive = Write("dbdatakit-gateway-win-x64.zip", "zip-bytes"u8.ToArray());

        Assert.Equal(ArtifactKinds.Nupkg, ManifestBuilder.InferKind(Path.GetFileName(nupkg), nupkg));
        Assert.Equal(ArtifactKinds.File, ManifestBuilder.InferKind(Path.GetFileName(staticLibrary), staticLibrary));
        Assert.Equal(ArtifactKinds.Deb, ManifestBuilder.InferKind(Path.GetFileName(deb), deb));
        Assert.Equal(ArtifactKinds.Zip, ManifestBuilder.InferKind(Path.GetFileName(notAnArchive), notAnArchive));
    }

    [Fact]
    public void A_built_manifest_takes_the_kind_from_the_bytes()
    {
        Write("dbdatakit-gateway-1.4.0-linux-x64.tar.xz", "xz"u8.ToArray());
        Write("dbdatakit-gateway-1.4.0-osx-arm64", Gzip(TarBytes()));

        var m = ManifestBuilder.Build(new ManifestBuildOptions { Product = "dbdatakit-gateway", Version = "1.4.0", BaseUrl = "https://example.invalid/r" }, _dir);

        Assert.Contains(m.Artifacts, a => a.Rid == "linux-x64" && a.Kind == ArtifactKinds.Tarball);
        Assert.Contains(m.Artifacts, a => a.Rid == "osx-arm64" && a.Kind == ArtifactKinds.Tarball);
    }

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static byte[] TarBytes()
    {
        using var stream = new MemoryStream();
        using (var writer = new TarWriter(stream, TarEntryFormat.Pax, leaveOpen: true))
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "bin/dbdatakit-gateway") { DataStream = new MemoryStream("program"u8.ToArray()) });
        return stream.ToArray();
    }

    private static byte[] Gzip(byte[] data)
    {
        using var stream = new MemoryStream();
        using (var gzip = new GZipStream(stream, CompressionLevel.Fastest, leaveOpen: true)) gzip.Write(data);
        return stream.ToArray();
    }

    private static byte[] ZipBytes()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(zip.CreateEntry("bin/dbdatakit-gateway.exe").Open()))
            writer.Write("program");
        return stream.ToArray();
    }
}
