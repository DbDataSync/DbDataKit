using System.Security.Cryptography;
using System.Text.RegularExpressions;
using DbDataKit.Config.Yaml;
using DbDataKit.Files;

namespace DbDataKit.Runner.Packaging;

/// <summary>
/// One archive an integration project declares in <c>archives.yaml</c>: fetched from <paramref name="Url"/> (https, checked against <paramref name="Sha256"/>) or read from <paramref name="File"/> of the project,
/// for one <paramref name="Platform"/> or for every one when null; the files of its folder <paramref name="Path"/> (the whole archive when null) go into <c>files/bin/</c>, or into <c>bin/&lt;Into&gt;</c>.
/// </summary>
public sealed record ProjectArchive(string Name, string? Url, string? File, string? Sha256, string? Platform, string? Path, string? Into, int Line);

/// <summary>An archive the build could not fetch or unpack, naming it; the build answers it as a finding at the archive's line of <c>archives.yaml</c>.</summary>
public sealed class ArchiveFetchException(ProjectArchive archive, string message, Exception inner) : IOException(message, inner)
{
    public ProjectArchive Archive { get; } = archive;
}

/// <summary>An archive ready for the package: unpacked once, in the build cache, at <paramref name="Folder"/>.</summary>
public sealed record UnpackedArchive(ProjectArchive Archive, string Sha256, string Folder);

/// <summary>
/// The dependencies of an integration that are not NuGet packages (<c>archives.yaml</c>, format <c>archives/1</c>): natives a NuGet package does not carry, system libraries the Runner's image lacks, and libraries
/// that expect a folder of their own. Each archive is fetched through the handler the build is given (a server's outbound gate), checked against its SHA-256, kept once by that hash in the build cache
/// (<c>archives/objects/</c>, a <see cref="ContentFolder"/>), unpacked once into <c>archives/unpacked/&lt;sha256&gt;/</c> with <see cref="ArchiveUnpacker"/>, and copied into the package beside the assemblies.
/// The build runs nothing it unpacks. Design: docs/integrations.md#archives-that-are-not-nuget-packages
/// <code>
/// schema: archives/1
/// archives:
///   - name: fontconfig
///     url: https://example.org/fontconfig-2.15.0-linux-x64.tar.gz
///     sha256: 0f3c...                 # 64 hexadecimal digits; required with url
///     platform: linux-x64             # only a build for this platform takes it; every build when left out
///     path: usr/lib/x86_64-linux-gnu  # the folder of the archive to take; the whole archive when left out
///   - name: fonts
///     file: vendor/fonts.zip          # a file of the project; sha256 is checked when given
///     into: fonts                     # a folder under bin/; bin/ itself when left out
/// </code>
/// </summary>
public static partial class ProjectArchives
{
    public const string FileName = "archives.yaml";

    public const int FormatVersion = 1;

    public const string FormatId = "archives/1";

    /// <summary>The code of every finding about an archive.</summary>
    public const string Code = "DBD-INT-ARCHIVE";

    /// <summary>The most an archive may be, and unpack to, unless the build says otherwise (<see cref="PackageBuildOptions.ArchiveLimitBytes"/>).</summary>
    public const long DefaultLimitBytes = 1L << 30;

    private static readonly string[] TopKeys = ["schema", "archives"];

    private static readonly string[] ArchiveKeys = ["name", "url", "file", "sha256", "platform", "path", "into"];

    /// <summary>
    /// The archives of <paramref name="root"/>'s <c>archives.yaml</c>, read strictly (an unknown key, a missing hash, an address that is not https, a path that leaves its folder are findings with the line);
    /// empty when the project has no such file, null when the file has errors.
    /// </summary>
    public static IReadOnlyList<ProjectArchive>? Read(string root, List<BuildDiagnostic> diagnostics)
    {
        var path = System.IO.Path.Combine(root, FileName);
        if (!System.IO.File.Exists(path)) return [];
        var found = new List<ConfigDiagnostic>();
        var node = StrictYamlReader.Read(System.IO.File.ReadAllText(path), FileName, found);
        var archives = node is null ? null : new Reader(found).Read(node);
        if (node is null && found.Count == 0) found.Add(DefaultDiagnosticCatalog.Instance.Create(SharedCodes.InvalidValue, FileName, 1, 1, $"{FileName} is empty; it starts with `schema: {FormatId}`."));
        diagnostics.AddRange(found.Select(d => new BuildDiagnostic(d.Severity == ConfigSeverity.Error ? "error" : "warning", Code, d.Message, FileName, d.Line > 0 ? d.Line : null)));
        return found.HasErrors() ? null : archives;
    }

    /// <summary>The archives a build for <paramref name="platform"/> takes: those for that platform and those for every platform.</summary>
    public static IReadOnlyList<ProjectArchive> For(IReadOnlyList<ProjectArchive> archives, string platform) => [.. archives.Where(a => a.Platform is null || a.Platform == platform)];

    /// <summary>
    /// Makes each archive ready: a file of the project, or the cache's copy, or a download through <see cref="PackageBuildOptions.ArchiveHandler"/>; checked against its hash and unpacked once into the cache.
    /// A missing file, a hash that differs and an answer that is not 200 are findings in <paramref name="diagnostics"/>, and the archive is left out; a connection that fails or an archive that is refused while
    /// unpacking is an <see cref="ArchiveFetchException"/> naming the archive.
    /// </summary>
    public static async Task<IReadOnlyList<UnpackedArchive>> PrepareAsync(string root, IReadOnlyList<ProjectArchive> archives, PackageBuildOptions options, List<BuildDiagnostic> diagnostics, CancellationToken cancellationToken)
    {
        var ready = new List<UnpackedArchive>();
        if (archives.Count == 0) return ready;
        var cache = System.IO.Path.Combine(options.CacheDirectory, "archives");
        var objects = new ContentFolder(System.IO.Path.Combine(cache, "objects"));
        HttpClient? client = null;
        try
        {
            foreach (var archive in archives)
            {
                string? file;
                string? sha;
                if (archive.File is { } local)
                {
                    file = System.IO.Path.Combine(root, local.Replace('/', System.IO.Path.DirectorySeparatorChar));
                    if (!System.IO.File.Exists(file))
                    {
                        diagnostics.Add(BuildDiagnostic.Error(Code, $"The archive {archive.Name} is the file {local} of the project, and there is no such file.", FileName, archive.Line));
                        continue;
                    }

                    sha = HashOf(file);
                    if (archive.Sha256 is { } expected && !string.Equals(expected, sha, StringComparison.OrdinalIgnoreCase))
                    {
                        diagnostics.Add(Mismatch(archive, local, sha));
                        continue;
                    }
                }
                else
                {
                    sha = archive.Sha256!.ToLowerInvariant();
                    if (!objects.Has(sha))
                    {
                        if (options.Offline)
                        {
                            diagnostics.Add(BuildDiagnostic.Error(Code, $"The archive {archive.Name} is not in the build's cache, and the build is offline: it is fetched from {archive.Url} by a build that is not.", FileName, archive.Line));
                            continue;
                        }

                        client ??= new HttpClient(options.ArchiveHandler?.Invoke() ?? new SocketsHttpHandler(), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
                        if (!await DownloadAsync(client, archive, objects, options.ArchiveLimitBytes, diagnostics, cancellationToken).ConfigureAwait(false)) continue;
                    }

                    file = objects.ObjectPath(sha);
                }

                ready.Add(new UnpackedArchive(archive, sha, Unpack(archive, file, sha, System.IO.Path.Combine(cache, "unpacked"), options.ArchiveLimitBytes)));
            }
        }
        finally
        {
            client?.Dispose();
        }

        return ready;
    }

    /// <summary>
    /// Copies the files of each archive's folder into <c>bin/</c> (or <c>bin/&lt;into&gt;</c>) under <paramref name="filesFolder"/> and adds them to <paramref name="written"/>. A file that would replace one the build
    /// wrote or another archive's is a finding naming both, and so is a <c>path</c> the archive does not have.
    /// </summary>
    public static void Place(IReadOnlyList<UnpackedArchive> archives, string filesFolder, List<string> written, List<BuildDiagnostic> diagnostics)
    {
        var from = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (archive, _, folder) in archives)
        {
            var source = archive.Path is null ? folder : System.IO.Path.Combine(folder, archive.Path.Replace('/', System.IO.Path.DirectorySeparatorChar));
            if (!Directory.Exists(source))
            {
                diagnostics.Add(BuildDiagnostic.Error(Code, $"The archive {archive.Name} has no folder {archive.Path}; `path` names a folder of the archive.", FileName, archive.Line));
                continue;
            }

            var into = archive.Into is null ? "bin/" : $"bin/{archive.Into}/";
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var relative = into + System.IO.Path.GetRelativePath(source, file).Replace('\\', '/');
                if (written.Contains(relative, StringComparer.OrdinalIgnoreCase))
                {
                    var other = from.TryGetValue(relative, out var name) ? $"the archive {name}" : "the build";
                    diagnostics.Add(BuildDiagnostic.Error(Code, $"The archive {archive.Name} has {relative}, which {other} writes too; one package holds one file of a name. Take another `path`, or put it `into` a folder of its own.", FileName, archive.Line));
                    continue;
                }

                var target = System.IO.Path.Combine(filesFolder, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
                System.IO.File.Copy(file, target, overwrite: false);
                written.Add(relative);
                from[relative] = archive.Name;
            }
        }
    }

    private static BuildDiagnostic Mismatch(ProjectArchive archive, string where, string actual) =>
        BuildDiagnostic.Error(Code, $"The archive {archive.Name} ({where}) has the SHA-256 {actual}, and {FileName} says {archive.Sha256!.ToLowerInvariant()}; it is not used. Check where the archive comes from before you write its hash.", FileName, archive.Line);

    private static async Task<bool> DownloadAsync(HttpClient client, ProjectArchive archive, ContentFolder objects, long limit, List<BuildDiagnostic> diagnostics, CancellationToken cancellationToken)
    {
        var partial = System.IO.Path.Combine(objects.Directory, $".download-{Guid.NewGuid():N}");
        try
        {
            HttpResponseMessage response;
            try
            {
                response = await client.GetAsync(archive.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                throw new ArchiveFetchException(archive, $"The archive {archive.Name} could not be fetched from {archive.Url}: {ex.Message}{(ex.InnerException is { } inner ? " " + inner.Message : "")}", ex);
            }

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    diagnostics.Add(BuildDiagnostic.Error(Code, $"The archive {archive.Name} could not be fetched: {archive.Url} answered {(int)response.StatusCode} {response.ReasonPhrase}.", FileName, archive.Line));
                    return false;
                }

                if (response.Content.Headers.ContentLength is > 0 and var length && length > limit)
                {
                    diagnostics.Add(BuildDiagnostic.Error(Code, $"The archive {archive.Name} is {length} bytes, more than the {ArchiveUnpacker.Size(limit)} an archive may be.", FileName, archive.Line));
                    return false;
                }

                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long total = 0;
                await using (var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                await using (var target = System.IO.File.Create(partial))
                {
                    var buffer = new byte[81920];
                    int read;
                    while ((read = await body.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        total += read;
                        if (total > limit)
                        {
                            diagnostics.Add(BuildDiagnostic.Error(Code, $"The archive {archive.Name} from {archive.Url} is more than the {ArchiveUnpacker.Size(limit)} an archive may be.", FileName, archive.Line));
                            return false;
                        }

                        hash.AppendData(buffer, 0, read);
                        await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    }
                }

                var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
                if (!string.Equals(actual, archive.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    diagnostics.Add(Mismatch(archive, archive.Url!, actual));
                    return false;
                }

                objects.Adopt(partial, actual);
                return true;
            }
        }
        finally
        {
            if (System.IO.File.Exists(partial)) System.IO.File.Delete(partial);
        }
    }

    /// <summary>The archive unpacked in <c>&lt;unpacked&gt;/&lt;sha256&gt;</c>, once: a later build of any project that names the same archive reads that folder.</summary>
    private static string Unpack(ProjectArchive archive, string file, string sha, string unpacked, long limit)
    {
        var folder = System.IO.Path.Combine(unpacked, sha);
        if (Directory.Exists(folder)) return folder;
        var kind = ArchiveUnpacker.Detect(file);
        var where = archive.Url ?? archive.File;
        if (kind is null)
            throw new ArchiveFetchException(archive, $"The archive {archive.Name} ({where}) is neither a zip file nor a gzip-compressed tar file.", new InvalidDataException($"{file} starts with neither PK nor 1F 8B."));
        var partial = System.IO.Path.Combine(unpacked, $".{sha}-{Guid.NewGuid():N}");
        try
        {
            try
            {
                ArchiveUnpacker.Unpack(file, kind.Value, partial, new UnpackLimits(limit));
            }
            catch (ArchiveRefusedException ex)
            {
                throw new ArchiveFetchException(archive, $"The archive {archive.Name} ({where}) is not unpacked: {ex.Message}", ex);
            }

            try
            {
                Directory.Move(partial, folder);
            }
            // recovery: another build unpacked the same archive first, and its folder is the same content
            catch (IOException) when (Directory.Exists(folder))
            {
            }

            return folder;
        }
        finally
        {
            if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);
        }
    }

    private static string HashOf(string file)
    {
        using var stream = System.IO.File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,63}$")]
    private static partial Regex NamePattern();

    [GeneratedRegex("^[0-9a-fA-F]{64}$")]
    private static partial Regex HashPattern();

    private sealed class Reader(List<ConfigDiagnostic> diagnostics) : YamlFieldReader(FileName, diagnostics)
    {
        public IReadOnlyList<ProjectArchive>? Read(YamlNode root)
        {
            if (root is not YamlMapping map)
            {
                Add(SharedCodes.InvalidValue, root, $"{FileName} is a mapping that starts with `schema: {FormatId}`.");
                return null;
            }

            if (map.Entries.FirstOrDefault() is not { Key.Value: "schema" } first || first.Value is not YamlScalar { Value: var schema })
            {
                Add(SharedCodes.MissingKey, map, $"{FileName} starts with `schema: {FormatId}`.", $"Write `schema: {FormatId}` as the first line.");
                return null;
            }

            if (schema != FormatId)
            {
                Add(SharedCodes.InvalidValue, first.Value, $"{FileName} says `schema: {schema}`; this version reads `{FormatId}`.", $"Write `schema: {FormatId}`.");
                return null;
            }

            CheckKeys(map, TopKeys, FileName);
            var list = new List<ProjectArchive>();
            switch (map.Get("archives"))
            {
                case null:
                    return list;
                case YamlSequence items:
                    foreach (var item in items.Items)
                        if (ReadArchive(item) is { } archive)
                        {
                            if (list.Any(a => a.Name == archive.Name)) Add(SharedCodes.InvalidValue, item, $"Two archives are called {archive.Name}; each has a name of its own.");
                            else list.Add(archive);
                        }

                    return list;
                case var other:
                    Add(SharedCodes.InvalidValue, other, "`archives` is a list of archives, each a mapping with `name` and `url` and `sha256`, or `name` and `file`.");
                    return null;
            }
        }

        private ProjectArchive? ReadArchive(YamlNode node)
        {
            if (node is not YamlMapping map)
            {
                Add(SharedCodes.InvalidValue, node, "An archive is a mapping: `name`, then `url` and `sha256`, or `file`.");
                return null;
            }

            var before = Diagnostics.Count;
            CheckKeys(map, ArchiveKeys, "an archive");
            var name = Scalar(map, "name", required: true, map);
            if (name is not null && !NamePattern().IsMatch(name.Value))
                Add(SharedCodes.InvalidValue, name, $"The archive's name `{name.Value}` is lower-case letters, digits, `.`, `-` and `_`, starting with a letter or a digit.");
            var url = Scalar(map, "url", required: false, map);
            var file = Scalar(map, "file", required: false, map);
            var sha = Scalar(map, "sha256", required: false, map);
            if (url is null == (file is null))
                Add(SharedCodes.InvalidValue, map, $"The archive {name?.Value} names where it comes from once: `url` (an https address) or `file` (a file of the project).");
            if (url is not null && (!Uri.TryCreate(url.Value, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps))
                Add(SharedCodes.InvalidValue, url, $"`url` is `{url.Value}`; an archive is fetched from an https address.");
            if (url is not null && sha is null)
                Add(SharedCodes.MissingKey, map, $"The archive {name?.Value} comes from an address and has no `sha256`: the build uses an archive from the network only when its hash is the one written here.", "Add `sha256:` with the archive's SHA-256 as its publisher gives it.");
            if (sha is not null && !HashPattern().IsMatch(sha.Value))
                Add(SharedCodes.InvalidValue, sha, $"`sha256` is `{sha.Value}`; it is 64 hexadecimal digits.");
            if (file is not null) RelativePath(file, "file");
            var platform = Scalar(map, "platform", required: false, map);
            if (platform is not null && !RuntimePlatforms.IsSupported(platform.Value))
                Add(SharedCodes.InvalidValue, platform, $"`platform` is `{platform.Value}`; it is a platform a Runner runs on: {string.Join(", ", RuntimePlatforms.Supported)}.");
            var path = Scalar(map, "path", required: false, map);
            var into = Scalar(map, "into", required: false, map);
            var pathValue = path is null ? null : RelativePath(path, "path");
            var intoValue = into is null ? null : RelativePath(into, "into");
            if (Diagnostics.Skip(before).Any(d => d.Severity == ConfigSeverity.Error)) return null;
            return new ProjectArchive(name!.Value, url?.Value, file is null ? null : RelativePath(file, "file", report: false), sha?.Value.ToLowerInvariant(), platform?.Value, pathValue, intoValue, map.Line);
        }

        /// <summary>A path inside a folder, with <c>/</c> and no trailing one; a path that is absolute or has a <c>..</c> part is a finding.</summary>
        private string? RelativePath(YamlScalar value, string key, bool report = true)
        {
            var text = value.Value.Replace('\\', '/').Trim('/');
            var parts = text.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToList();
            if (value.Value.StartsWith('/') || value.Value.StartsWith('\\') || (value.Value.Length >= 2 && value.Value[1] == ':') || parts.Contains("..") || parts.Count == 0)
            {
                if (report) Add(SharedCodes.InvalidValue, value, $"`{key}` is `{value.Value}`; it is a path inside its folder, without `..`.");
                return null;
            }

            return string.Join('/', parts);
        }
    }
}
