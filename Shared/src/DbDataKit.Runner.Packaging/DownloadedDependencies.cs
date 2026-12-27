using System.Security.Cryptography;
using System.Text.RegularExpressions;
using DbDataKit.Config.Yaml;
using DbDataKit.Files;

namespace DbDataKit.Runner.Packaging;

/// <summary>
/// One downloaded dependency an integration project declares in <c>downloaded-dependencies.yaml</c>: an archive fetched from <paramref name="Url"/> (https, checked against <paramref name="Sha256"/>) or read
/// from <paramref name="File"/> of the project, for one <paramref name="Platform"/> or for every one when null. The files of its folder <paramref name="SourcePath"/> (the whole archive when null) are copied
/// into the package's folder <paramref name="TargetPath"/> (<c>bin</c> unless the file says otherwise).
/// </summary>
public sealed record DownloadedDependency(string Name, string? Url, string? File, string? Sha256, string? Platform, string? SourcePath, string TargetPath, int Line);

/// <summary>A downloaded dependency the build could not fetch or unpack, naming it; the build answers it as a finding at the dependency's line of <c>downloaded-dependencies.yaml</c>.</summary>
public sealed class DependencyDownloadException(DownloadedDependency dependency, string message, Exception inner) : IOException(message, inner)
{
    public DownloadedDependency Dependency { get; } = dependency;
}

/// <summary>A downloaded dependency ready for the package: its archive unpacked once, in the build cache, at <paramref name="Folder"/>.</summary>
public sealed record UnpackedDependency(DownloadedDependency Dependency, string Sha256, string Folder);

/// <summary>
/// The dependencies of an integration that are not NuGet packages (<c>downloaded-dependencies.yaml</c>, format <c>downloaded-dependencies/1</c>): natives a NuGet package does not carry, system libraries the
/// Runner's image lacks, and folders a library expects. Each is an archive, fetched through the handler the build is given (a server's outbound gate), checked against its SHA-256, kept once by that hash in
/// the build cache (<c>downloads/objects/</c>, a <see cref="ContentFolder"/>), unpacked once into <c>downloads/unpacked/&lt;sha256&gt;/</c> with <see cref="ArchiveUnpacker"/>, and the files of its
/// <c>source_path</c> are copied into the package's <c>target_path</c>. The build runs nothing it unpacks. Design: docs/integrations.md#downloaded-dependencies
/// <code>
/// schema: downloaded-dependencies/1
/// dependencies:
///   - name: fontconfig
///     url: https://example.org/fontconfig-2.15.0-linux-x64.tar.gz
///     sha256: 0f3c...                        # 64 hexadecimal digits; required with url
///     platform: linux-x64                    # only a build for this platform takes it; every build when left out
///     source_path: usr/lib/x86_64-linux-gnu  # the folder of the archive whose files are used; the whole archive when left out
///   - name: fonts
///     file: vendor/fonts.zip                 # a file of the project; sha256 is checked when given
///     target_path: bin/fonts/                # the package's folder the files are copied into; bin/ when left out
/// </code>
/// </summary>
public static partial class DownloadedDependencies
{
    public const string FileName = "downloaded-dependencies.yaml";

    public const int FormatVersion = 1;

    public const string FormatId = "downloaded-dependencies/1";

    /// <summary>The code of every finding about a downloaded dependency.</summary>
    public const string Code = "DBD-INT-DOWNLOAD";

    /// <summary>The package's folder a dependency's files are copied into when the file names none.</summary>
    public const string DefaultTargetPath = "bin";

    /// <summary>The most a downloaded dependency's archive may be, and unpack to, unless the build says otherwise (<see cref="PackageBuildOptions.DownloadLimitBytes"/>).</summary>
    public const long DefaultLimitBytes = 1L << 30;

    private static readonly string[] TopKeys = ["schema", "dependencies"];

    private static readonly string[] DependencyKeys = ["name", "url", "file", "sha256", "platform", "source_path", "target_path"];

    /// <summary>
    /// The downloaded dependencies of <paramref name="root"/>'s <c>downloaded-dependencies.yaml</c>, read strictly (an unknown key, a missing hash, an address that is not https, a path that leaves its folder are findings with the line);
    /// empty when the project has no such file, null when the file has errors.
    /// </summary>
    public static IReadOnlyList<DownloadedDependency>? Read(string root, List<BuildDiagnostic> diagnostics)
    {
        var path = System.IO.Path.Combine(root, FileName);
        if (!System.IO.File.Exists(path)) return [];
        var found = new List<ConfigDiagnostic>();
        var node = StrictYamlReader.Read(System.IO.File.ReadAllText(path), FileName, found);
        var dependencies = node is null ? null : new Reader(found).Read(node);
        if (node is null && found.Count == 0) found.Add(DefaultDiagnosticCatalog.Instance.Create(SharedCodes.InvalidValue, FileName, 1, 1, $"{FileName} is empty; it starts with `schema: {FormatId}`."));
        diagnostics.AddRange(found.Select(d => new BuildDiagnostic(d.Severity == ConfigSeverity.Error ? "error" : "warning", Code, d.Message, FileName, d.Line > 0 ? d.Line : null)));
        return found.HasErrors() ? null : dependencies;
    }

    /// <summary>The dependencies a build for <paramref name="platform"/> takes: those for that platform and those for every platform.</summary>
    public static IReadOnlyList<DownloadedDependency> For(IReadOnlyList<DownloadedDependency> dependencies, string platform) => [.. dependencies.Where(d => d.Platform is null || d.Platform == platform)];

    /// <summary>
    /// Makes each dependency ready: a file of the project, or the cache's copy, or a download through <see cref="PackageBuildOptions.DownloadHandler"/>; checked against its hash and unpacked once into the cache.
    /// A missing file, a hash that differs and an answer that is not 200 are findings in <paramref name="diagnostics"/>, and the dependency is left out; a connection that fails or an archive that is refused while
    /// unpacking is a <see cref="DependencyDownloadException"/> naming the dependency.
    /// </summary>
    public static async Task<IReadOnlyList<UnpackedDependency>> PrepareAsync(string root, IReadOnlyList<DownloadedDependency> dependencies, PackageBuildOptions options, List<BuildDiagnostic> diagnostics, CancellationToken cancellationToken)
    {
        var ready = new List<UnpackedDependency>();
        if (dependencies.Count == 0) return ready;
        var cache = System.IO.Path.Combine(options.CacheDirectory, "downloads");
        var objects = new ContentFolder(System.IO.Path.Combine(cache, "objects"));
        HttpClient? client = null;
        try
        {
            foreach (var dependency in dependencies)
            {
                string? file;
                string? sha;
                if (dependency.File is { } local)
                {
                    file = System.IO.Path.Combine(root, local.Replace('/', System.IO.Path.DirectorySeparatorChar));
                    if (!System.IO.File.Exists(file))
                    {
                        diagnostics.Add(BuildDiagnostic.Error(Code, $"The downloaded dependency {dependency.Name} is the file {local} of the project, and there is no such file.", FileName, dependency.Line));
                        continue;
                    }

                    sha = HashOf(file);
                    if (dependency.Sha256 is { } expected && !string.Equals(expected, sha, StringComparison.OrdinalIgnoreCase))
                    {
                        diagnostics.Add(Mismatch(dependency, local, sha));
                        continue;
                    }
                }
                else
                {
                    sha = dependency.Sha256!.ToLowerInvariant();
                    if (!objects.Has(sha))
                    {
                        if (options.Offline)
                        {
                            diagnostics.Add(BuildDiagnostic.Error(Code, $"The downloaded dependency {dependency.Name} is not in the build's cache, and the build is offline: it is fetched from {dependency.Url} by a build that is not.", FileName, dependency.Line));
                            continue;
                        }

                        client ??= new HttpClient(options.DownloadHandler?.Invoke() ?? new SocketsHttpHandler(), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
                        if (!await DownloadAsync(client, dependency, objects, options.DownloadLimitBytes, diagnostics, cancellationToken).ConfigureAwait(false)) continue;
                    }

                    file = objects.ObjectPath(sha);
                }

                ready.Add(new UnpackedDependency(dependency, sha, Unpack(dependency, file, sha, System.IO.Path.Combine(cache, "unpacked"), options.DownloadLimitBytes)));
            }
        }
        finally
        {
            client?.Dispose();
        }

        return ready;
    }

    /// <summary>
    /// Copies the files of each dependency's <c>source_path</c> into its <c>target_path</c> under <paramref name="filesFolder"/> and adds them to <paramref name="written"/>. A file that would replace one the
    /// build wrote or another dependency's is a finding naming both, and so is a <c>source_path</c> the archive does not have.
    /// </summary>
    public static void Place(IReadOnlyList<UnpackedDependency> dependencies, string filesFolder, List<string> written, List<BuildDiagnostic> diagnostics)
    {
        var from = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (dependency, _, folder) in dependencies)
        {
            var source = dependency.SourcePath is null ? folder : System.IO.Path.Combine(folder, dependency.SourcePath.Replace('/', System.IO.Path.DirectorySeparatorChar));
            if (!Directory.Exists(source))
            {
                diagnostics.Add(BuildDiagnostic.Error(Code, $"The downloaded dependency {dependency.Name} has no folder {dependency.SourcePath}; `source_path` names a folder of its archive.", FileName, dependency.Line));
                continue;
            }

            var into = dependency.TargetPath + "/";
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var relative = into + System.IO.Path.GetRelativePath(source, file).Replace('\\', '/');
                if (written.Contains(relative, StringComparer.OrdinalIgnoreCase))
                {
                    var other = from.TryGetValue(relative, out var name) ? $"the dependency {name}" : "the build";
                    diagnostics.Add(BuildDiagnostic.Error(Code, $"The downloaded dependency {dependency.Name} has {relative}, which {other} writes too; one package holds one file of a name. Take another `source_path`, or give it a `target_path` of its own.", FileName, dependency.Line));
                    continue;
                }

                var target = System.IO.Path.Combine(filesFolder, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
                System.IO.File.Copy(file, target, overwrite: false);
                written.Add(relative);
                from[relative] = dependency.Name;
            }
        }
    }

    private static BuildDiagnostic Mismatch(DownloadedDependency dependency, string where, string actual) =>
        BuildDiagnostic.Error(Code, $"The downloaded dependency {dependency.Name} ({where}) has the SHA-256 {actual}, and {FileName} says {dependency.Sha256!.ToLowerInvariant()}; it is not used. Check where it comes from before you write its hash.", FileName, dependency.Line);

    private static async Task<bool> DownloadAsync(HttpClient client, DownloadedDependency dependency, ContentFolder objects, long limit, List<BuildDiagnostic> diagnostics, CancellationToken cancellationToken)
    {
        var partial = System.IO.Path.Combine(objects.Directory, $".download-{Guid.NewGuid():N}");
        try
        {
            HttpResponseMessage response;
            try
            {
                response = await client.GetAsync(dependency.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                throw new DependencyDownloadException(dependency, $"The downloaded dependency {dependency.Name} could not be downloaded from {dependency.Url}: {ex.Message}{(ex.InnerException is { } inner ? " " + inner.Message : "")}", ex);
            }

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    diagnostics.Add(BuildDiagnostic.Error(Code, $"The downloaded dependency {dependency.Name} could not be downloaded: {dependency.Url} answered {(int)response.StatusCode} {response.ReasonPhrase}.", FileName, dependency.Line));
                    return false;
                }

                if (response.Content.Headers.ContentLength is > 0 and var length && length > limit)
                {
                    diagnostics.Add(BuildDiagnostic.Error(Code, $"The downloaded dependency {dependency.Name} is {length} bytes, more than the {ArchiveUnpacker.Size(limit)} a downloaded dependency may be.", FileName, dependency.Line));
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
                            diagnostics.Add(BuildDiagnostic.Error(Code, $"The downloaded dependency {dependency.Name} from {dependency.Url} is more than the {ArchiveUnpacker.Size(limit)} a downloaded dependency may be.", FileName, dependency.Line));
                            return false;
                        }

                        hash.AppendData(buffer, 0, read);
                        await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    }
                }

                var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
                if (!string.Equals(actual, dependency.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    diagnostics.Add(Mismatch(dependency, dependency.Url!, actual));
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

    /// <summary>
    /// The archive unpacked once into a folder of the cache: <c>&lt;unpacked&gt;/&lt;sha256&gt;</c> for the whole archive, and <c>&lt;sha256&gt;-&lt;key of the source_path&gt;</c> for the entries
    /// under a <c>source_path</c>. A later build of any project that names the same archive and folder reads that folder. Only the entries under <c>source_path</c> are unpacked and checked, so a
    /// Debian package whose documentation links into another package (Ubuntu's <c>libfontconfig1</c>) gives up its libraries. Design: docs/integrations.md#downloaded-dependencies
    /// </summary>
    private static string Unpack(DownloadedDependency dependency, string file, string sha, string unpacked, long limit)
    {
        var source = dependency.SourcePath?.Split('/');
        var folder = System.IO.Path.Combine(unpacked, source is null ? sha : $"{sha}-{Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(dependency.SourcePath!)))[..16]}");
        if (Directory.Exists(folder)) return folder;
        var kind = ArchiveUnpacker.Detect(file);
        var where = dependency.Url ?? dependency.File;
        if (kind is null)
            throw new DependencyDownloadException(dependency, $"The downloaded dependency {dependency.Name} ({where}) is not {ArchiveUnpacker.KindsInWords}.", new InvalidDataException($"{file} does not start with the bytes of any archive kind read."));
        var partial = System.IO.Path.Combine(unpacked, $".{sha}-{Guid.NewGuid():N}");
        try
        {
            try
            {
                ArchiveUnpacker.Unpack(file, kind.Value, partial, new UnpackLimits(limit), source is null ? null : entry => Under(entry, source) ? entry : null);
            }
            catch (ArchiveRefusedException ex)
            {
                throw new DependencyDownloadException(dependency, $"The downloaded dependency {dependency.Name} ({where}) is not unpacked: {ex.Message}", ex);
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

    /// <summary>Whether an entry's name, as the archive writes it (<c>./usr/lib/x86_64-linux-gnu/libfontconfig.so.1</c>), is in the folder <paramref name="source"/>; the unpacker checks the name of an entry it takes.</summary>
    private static bool Under(string entry, string[] source)
    {
        var parts = entry.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToList();
        return parts.Count > source.Length && parts.Take(source.Length).SequenceEqual(source, StringComparer.Ordinal);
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
        public IReadOnlyList<DownloadedDependency>? Read(YamlNode root)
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
            var list = new List<DownloadedDependency>();
            switch (map.Get("dependencies"))
            {
                case null:
                    return list;
                case YamlSequence items:
                    foreach (var item in items.Items)
                        if (ReadDependency(item) is { } dependency)
                        {
                            if (list.Any(a => a.Name == dependency.Name)) Add(SharedCodes.InvalidValue, item, $"Two dependencies are called {dependency.Name}; each has a name of its own.");
                            else list.Add(dependency);
                        }

                    return list;
                case var other:
                    Add(SharedCodes.InvalidValue, other, "`dependencies` is a list, each a mapping with `name` and `url` and `sha256`, or `name` and `file`.");
                    return null;
            }
        }

        private DownloadedDependency? ReadDependency(YamlNode node)
        {
            if (node is not YamlMapping map)
            {
                Add(SharedCodes.InvalidValue, node, "A downloaded dependency is a mapping: `name`, then `url` and `sha256`, or `file`.");
                return null;
            }

            var before = Diagnostics.Count;
            CheckKeys(map, DependencyKeys, "a downloaded dependency");
            var name = Scalar(map, "name", required: true, map);
            if (name is not null && !NamePattern().IsMatch(name.Value))
                Add(SharedCodes.InvalidValue, name, $"The dependency's name `{name.Value}` is lower-case letters, digits, `.`, `-` and `_`, starting with a letter or a digit.");
            var url = Scalar(map, "url", required: false, map);
            var file = Scalar(map, "file", required: false, map);
            var sha = Scalar(map, "sha256", required: false, map);
            if (url is null == (file is null))
                Add(SharedCodes.InvalidValue, map, $"The dependency {name?.Value} names where it comes from once: `url` (an https address) or `file` (a file of the project).");
            if (url is not null && (!Uri.TryCreate(url.Value, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps))
                Add(SharedCodes.InvalidValue, url, $"`url` is `{url.Value}`; a dependency is downloaded from an https address.");
            if (url is not null && sha is null)
                Add(SharedCodes.MissingKey, map, $"The dependency {name?.Value} comes from an address and has no `sha256`: the build uses a download only when its hash is the one written here.", "Add `sha256:` with the archive's SHA-256 as its publisher gives it.");
            if (sha is not null && !HashPattern().IsMatch(sha.Value))
                Add(SharedCodes.InvalidValue, sha, $"`sha256` is `{sha.Value}`; it is 64 hexadecimal digits.");
            if (file is not null) RelativePath(file, "file");
            var platform = Scalar(map, "platform", required: false, map);
            if (platform is not null && !RuntimePlatforms.IsSupported(platform.Value))
                Add(SharedCodes.InvalidValue, platform, $"`platform` is `{platform.Value}`; it is a platform a Runner runs on: {string.Join(", ", RuntimePlatforms.Supported)}.");
            var source = Scalar(map, "source_path", required: false, map);
            var target = Scalar(map, "target_path", required: false, map);
            var sourceValue = source is null ? null : RelativePath(source, "source_path");
            var targetValue = target is null ? DefaultTargetPath : RelativePath(target, "target_path");
            if (Diagnostics.Skip(before).Any(d => d.Severity == ConfigSeverity.Error)) return null;
            return new DownloadedDependency(name!.Value, url?.Value, file is null ? null : RelativePath(file, "file", report: false), sha?.Value.ToLowerInvariant(), platform?.Value, sourceValue, targetValue!, map.Line);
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
