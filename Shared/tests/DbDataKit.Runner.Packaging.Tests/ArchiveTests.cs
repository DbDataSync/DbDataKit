using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace DbDataKit.Runner.Packaging.Tests;

/// <summary>
/// Dependencies that are not NuGet packages (docs/integrations.md, "Archives that are not NuGet packages"): an archive the project names in <c>archives.yaml</c>, by address and SHA-256 or as a file of the
/// project, is fetched through the build's handler, checked against its hash, kept once in the cache and unpacked for the build's platform into <c>files/bin/</c> beside the assemblies.
/// </summary>
public sealed class ArchiveTests
{
    private const string Address = "https://downloads.example/fontconfig-linux-x64.tar.gz";

    /// <summary>Answers every request with the archive and counts the requests; nothing reaches a network.</summary>
    private sealed class Served(byte[] archive, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int Requests;

        public List<Uri> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Requests);
            Asked.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(archive) });
        }
    }

    private static byte[] TarGz(params (string Name, string? Text, string? Link)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
        using (var writer = new TarWriter(gzip, TarEntryFormat.Pax))
            foreach (var (name, text, link) in entries)
                writer.WriteEntry(link is null
                    ? new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text!)) }
                    : new PaxTarEntry(TarEntryType.SymbolicLink, name) { LinkName = link });
        return buffer.ToArray();
    }

    private static readonly byte[] Fontconfig = TarGz(
        ("usr/lib/libfontconfig.so.1.12.0", "fontconfig for linux", null),
        ("usr/lib/libfontconfig.so.1", null, "libfontconfig.so.1.12.0"),
        ("usr/share/doc/README", "not taken", null));

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static Scratch Project(string archives)
    {
        var s = new Scratch();
        s.AddGreeter();
        s.Write("package.yaml", Scratch.Manifest);
        s.Write("src/greet.csx", Scratch.Job);
        s.Write("archives.yaml", archives);
        return s;
    }

    private static string Fetched(string sha, string? platform = "linux-x64", string? path = "usr/lib") => $"""
        schema: archives/1
        archives:
          - name: fontconfig
            url: {Address}
            sha256: {sha}
        {(platform is null ? "" : $"    platform: {platform}\n")}{(path is null ? "" : $"    path: {path}\n")}
        """;

    private static Task<PackageBuildResult> Build(Scratch s, string platform, HttpMessageHandler? handler = null, string output = "out", bool offline = false) =>
        CsxPackageBuilder.BuildAsync(s.Project, Path.Combine(s.Root, output), new PackageBuildOptions
        {
            CacheDirectory = s.Cache, Sources = [new DbDataKit.Scripting.PackageSource(s.Feed)], Platform = platform, Offline = offline,
            ArchiveHandler = handler is null ? null : () => new Forward(handler),
        });

    /// <summary>A handler the build's client may dispose, passing each request on to the test's handler, which the test keeps.</summary>
    private sealed class Forward(HttpMessageHandler inner) : DelegatingHandler(new Keep(inner));

    private sealed class Keep(HttpMessageHandler inner) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _invoker = new(inner, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => _invoker.SendAsync(request, cancellationToken);
    }

    private static string Out(Scratch s, string relative, string output = "out") => Path.Combine(s.Root, output, relative.Replace('/', Path.DirectorySeparatorChar));

    [Fact]
    public async Task An_archive_by_address_is_fetched_checked_and_unpacked_beside_the_assemblies_and_the_package_is_for_its_platform()
    {
        using var s = Project(Fetched(Sha(Fontconfig)));
        var served = new Served(Fontconfig);

        var result = await Build(s, "linux-x64", served);

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
        Assert.Equal([new Uri(Address)], served.Asked);
        Assert.Equal("fontconfig for linux", File.ReadAllText(Out(s, "files/bin/libfontconfig.so.1.12.0")));
        // the link of the archive is a copy of the file it names, under the name a native library asks for
        Assert.Equal("fontconfig for linux", File.ReadAllText(Out(s, "files/bin/libfontconfig.so.1")));
        Assert.Contains("bin/libfontconfig.so.1", result.Files!);
        Assert.False(File.Exists(Out(s, "files/bin/README")));
        Assert.Equal("linux-x64", PackageManifestReader.LoadFile(Out(s, "package.yaml")).ThrowIfInvalid().Platform);
        Assert.Contains(result.Diagnostics, d => d.Code == ProjectArchives.Code && d.Severity == "info" && d.Message.Contains("fontconfig"));
    }

    [Fact]
    public async Task An_archive_whose_hash_differs_is_refused_naming_it_and_both_hashes_and_is_not_kept()
    {
        var written = new string('0', 64);
        using var s = Project(Fetched(written));

        var result = await Build(s, "linux-x64", new Served(Fontconfig));

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Diagnostics, d => d.IsError);
        Assert.Equal(ProjectArchives.Code, error.Code);
        Assert.Equal(ProjectArchives.FileName, error.File);
        Assert.Equal(3, error.Line);
        Assert.Contains($"The archive fontconfig ({Address}) has the SHA-256 {Sha(Fontconfig)}, and archives.yaml says {written}", error.Message);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(s.Cache, "archives", "objects"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task The_archive_is_stored_once_and_a_second_build_of_another_version_fetches_nothing()
    {
        using var s = Project(Fetched(Sha(Fontconfig)));
        var served = new Served(Fontconfig);

        var first = await Build(s, "linux-x64", served, "out-1");
        s.Write("src/greet.csx", Scratch.Job + "\n// another version\n");
        var second = await Build(s, "linux-x64", served, "out-2");

        Assert.True(first.Succeeded && second.Succeeded, string.Join("; ", first.Diagnostics.Concat(second.Diagnostics)));
        Assert.Equal(1, served.Requests);
        Assert.Equal([Sha(Fontconfig)], Directory.EnumerateFiles(Path.Combine(s.Cache, "archives", "objects"), "*", SearchOption.AllDirectories).Select(Path.GetFileName));
        Assert.Single(Directory.EnumerateDirectories(Path.Combine(s.Cache, "archives", "unpacked")));
        Assert.Equal("fontconfig for linux", File.ReadAllText(Out(s, "files/bin/libfontconfig.so.1", "out-2")));
    }

    [Fact]
    public async Task An_offline_build_uses_the_cache_and_says_so_when_the_archive_is_not_there()
    {
        using var s = Project(Fetched(Sha(Fontconfig)));

        var fetched = await Build(s, "linux-x64", new Served(Fontconfig));
        var offline = await Build(s, "linux-x64", output: "out-offline", offline: true);
        Directory.Delete(Path.Combine(s.Cache, "archives"), recursive: true);
        var refused = await Build(s, "linux-x64", output: "out-refused", offline: true);

        Assert.Contains(refused.Diagnostics, d => d.IsError && d.Message.Contains("is not in the build's cache, and the build is offline"));
        Assert.True(fetched.Succeeded && offline.Succeeded, string.Join("; ", fetched.Diagnostics.Concat(offline.Diagnostics)));
    }

    [Fact]
    public async Task A_build_for_another_platform_takes_none_of_the_archive_and_says_why()
    {
        using var s = Project(Fetched(Sha(Fontconfig)));
        var served = new Served(Fontconfig);

        var result = await Build(s, "win-x64", served);

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
        Assert.Equal(0, served.Requests);
        Assert.False(File.Exists(Out(s, "files/bin/libfontconfig.so.1")));
        Assert.Null(PackageManifestReader.LoadFile(Out(s, "package.yaml")).ThrowIfInvalid().Platform);
        Assert.Contains(result.Diagnostics, d => d.Severity == "warning" && d.Message.Contains("No archive of archives.yaml is for win-x64 (they are for linux-x64)"));
    }

    [Fact]
    public async Task An_archive_that_is_a_file_of_the_project_goes_into_a_folder_of_its_own_and_binds_no_platform()
    {
        using var s = Project("""
            schema: archives/1
            archives:
              - name: fonts
                file: vendor/fonts.zip
                into: fonts
            """);
        Directory.CreateDirectory(Path.Combine(s.Project, "vendor"));
        using (var zip = ZipFile.Open(Path.Combine(s.Project, "vendor", "fonts.zip"), ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("conf.d/10-fonts.conf").Open()))
            writer.Write("<fontconfig/>");

        var result = await Build(s, "linux-x64");

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
        Assert.Equal("<fontconfig/>", File.ReadAllText(Out(s, "files/bin/fonts/conf.d/10-fonts.conf")));
        Assert.Null(PackageManifestReader.LoadFile(Out(s, "package.yaml")).ThrowIfInvalid().Platform);
    }

    [Fact]
    public async Task A_file_of_the_project_whose_hash_differs_from_the_written_one_is_refused()
    {
        using var s = Project($"""
            schema: archives/1
            archives:
              - name: vendored
                file: vendor/lib.tar.gz
                sha256: {new string('a', 64)}
            """);
        Directory.CreateDirectory(Path.Combine(s.Project, "vendor"));
        File.WriteAllBytes(Path.Combine(s.Project, "vendor", "lib.tar.gz"), Fontconfig);

        var result = await Build(s, "linux-x64");

        Assert.Contains(result.Diagnostics, d => d.IsError && d.Message.Contains($"The archive vendored (vendor/lib.tar.gz) has the SHA-256 {Sha(Fontconfig)}"));
    }

    [Fact]
    public async Task An_archive_that_escapes_its_folder_is_refused_naming_the_archive_and_the_entry()
    {
        var evil = TarGz(("../../escape.so", "x", null));
        using var s = Project(Fetched(Sha(evil), path: null));

        var result = await Build(s, "linux-x64", new Served(evil));

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Diagnostics, d => d.IsError);
        Assert.Equal(ProjectArchives.Code, error.Code);
        Assert.Contains("The archive fontconfig", error.Message);
        Assert.Contains("'../../escape.so' goes up a folder", error.Message);
        Assert.False(File.Exists(Path.Combine(s.Cache, "escape.so")));
    }

    [Fact]
    public async Task An_archive_larger_than_the_limit_is_refused_with_the_limit_in_words()
    {
        var big = TarGz(("lib.so", new string('x', 5000), null));
        using var s = Project(Fetched(Sha(big), path: null));

        var result = await CsxPackageBuilder.BuildAsync(s.Project, Path.Combine(s.Root, "out"), new PackageBuildOptions
        {
            CacheDirectory = s.Cache, Sources = [new DbDataKit.Scripting.PackageSource(s.Feed)], Platform = "linux-x64", ArchiveHandler = () => new Forward(new Served(big)), ArchiveLimitBytes = 4096,
        });

        Assert.Contains(result.Diagnostics, d => d.IsError && d.Message.Contains("The archive fontconfig") && d.Message.Contains("more than 4 KiB"));
    }

    [Fact]
    public async Task A_file_of_an_archive_with_the_name_of_a_built_file_is_refused_naming_both()
    {
        var clash = TarGz(("greeting.dll", "not the job", null));
        using var s = Project(Fetched(Sha(clash), platform: null, path: null));

        var result = await Build(s, "linux-x64", new Served(clash));

        Assert.Contains(result.Diagnostics, d => d.IsError && d.Message.Contains("The archive fontconfig has bin/greeting.dll, which the build writes too"));
    }

    [Fact]
    public async Task An_address_that_answers_with_an_error_is_a_finding_with_the_status()
    {
        using var s = Project(Fetched(Sha(Fontconfig)));

        var result = await Build(s, "linux-x64", new Served([], HttpStatusCode.NotFound));

        Assert.Contains(result.Diagnostics, d => d.IsError && d.Message.Contains($"{Address} answered 404"));
    }

    [Fact]
    public async Task A_connection_the_handler_refuses_is_a_finding_that_names_the_archive_and_the_address()
    {
        using var s = Project(Fetched(Sha(Fontconfig)));

        var result = await Build(s, "linux-x64", new Refusing());

        var error = Assert.Single(result.Diagnostics, d => d.IsError);
        Assert.Equal(3, error.Line);
        Assert.Contains($"The archive fontconfig could not be fetched from {Address}", error.Message);
        Assert.Contains("not on the outbound list", error.Message);
    }

    private sealed class Refusing : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("downloads.example:443 is not on the outbound list.");
    }

    [Theory]
    [InlineData("schema: archives/2\n", "this version reads `archives/1`")]
    [InlineData("schema: archives/1\narchives:\n  - name: x\n    url: http://plain.example/x.zip\n    sha256: " + "0000000000000000000000000000000000000000000000000000000000000000" + "\n", "fetched from an https address")]
    [InlineData("schema: archives/1\narchives:\n  - name: x\n    url: https://h.example/x.zip\n", "has no `sha256`")]
    [InlineData("schema: archives/1\narchives:\n  - name: x\n    file: ../outside.zip\n", "a path inside its folder")]
    [InlineData("schema: archives/1\narchives:\n  - name: x\n    file: a.zip\n    into: /etc\n", "a path inside its folder")]
    [InlineData("schema: archives/1\narchives:\n  - name: x\n    file: a.zip\n    platform: linux-arm64\n", "a platform a Runner runs on")]
    [InlineData("schema: archives/1\narchives:\n  - name: x\n    file: a.zip\n    url: https://h.example/x.zip\n    sha256: " + "0000000000000000000000000000000000000000000000000000000000000000" + "\n", "names where it comes from once")]
    [InlineData("schema: archives/1\narchives:\n  - name: x\n    file: a.zip\n    sha: 1\n", "Unknown key `sha`")]
    public async Task A_file_that_is_not_archives_1_is_refused_with_the_line(string text, string message)
    {
        using var s = Project(text);

        var result = await Build(s, "linux-x64");

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, d => d.IsError && d.File == ProjectArchives.FileName && d.Line is not null && d.Message.Contains(message));
    }
}
