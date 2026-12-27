namespace DbDataKit.Host;

/// <summary>
/// Where the host fetches a release by its version when the console asks for an upgrade to it: the host service's release
/// <c>dbdatakit/v&lt;version&gt;</c>, whose <c>images.json</c>, <c>SHA256SUMS</c> and attestation are at <c>&lt;base&gt;/dbdatakit/v&lt;version&gt;/&lt;file&gt;</c> (GitHub's
/// release downloads, or a mirror's https address or <c>file://</c> folder of the same layout). The two files are written into
/// <c>&lt;folders&gt;/releases/&lt;version&gt;/</c>, which only root reaches, and read there by <see cref="HostRelease.Read"/> against the trust given
/// (the suite's by default), the same check
/// <c>dbdatakit upgrade --images</c> makes; nothing the console sends but the version is used.
/// Design: docs/host-service.md#upgrade-from-the-console
/// </summary>
public sealed class HostReleaseSource(string baseAddress, string folders, HttpClient? http = null, ReleaseTrust? trust = null)
{
    /// <summary>The suite's release downloads on GitHub.</summary>
    public const string DefaultBase = "https://github.com/DbDataSync/DbDataKit/releases/download";

    /// <summary>The largest file of a release the host fetches: an <c>images.json</c> or a <c>SHA256SUMS</c> is a few kilobytes, an attestation some
    /// tens.</summary>
    public const int MaxFileBytes = 1024 * 1024;

    /// <summary>The release's files the host fetches.</summary>
    public static readonly IReadOnlyList<string> Files = ["images.json", HostRelease.SumsFile, ReleaseTrust.BundleFile];

    /// <summary>The folder a fetched release is kept in: <c>&lt;folders&gt;/releases/&lt;version&gt;</c>.</summary>
    public string FolderOf(string version) => Path.Combine(folders, DbDataKit.Hosting.Startup.HostFolderNames.ReleasesFolder, version);

    /// <summary>Why <paramref name="address"/> cannot be a base of releases, or null when it can: an https address or a <c>file://</c> folder.</summary>
    public static string? Problem(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.IsFile)
            ? null
            : "is not an https address or a file:// folder, like " + DefaultBase;

    /// <summary>Whether <paramref name="version"/> is written as a release's version (<see cref="HostInstall.IsReleaseVersion"/>), which also keeps it a plain folder name.</summary>
    public static bool IsVersion(string? version) => HostInstall.IsReleaseVersion(version);

    /// <summary>
    /// Fetches the release <paramref name="version"/>'s files, checks its attestation and <c>images.json</c> against it and against the
    /// <c>SHA256SUMS</c> beside it, and returns the release. A file that is missing, larger than <see cref="MaxFileBytes"/>, an attestation that does
    /// not check, a file whose hash it or the list does not hold, or a release that names another version, is refused with a
    /// <see cref="HostSettingsException"/> that names the file.
    /// </summary>
    public async Task<ReleaseImages> FetchAsync(string version, CancellationToken cancel)
    {
        if (!IsVersion(version)) throw new HostSettingsException($"'{version}' is not a release's version, like 2026.12.20.900.");
        var folder = FolderOf(version);
        var fetched = folder + ".new";
        if (Directory.Exists(fetched)) Directory.Delete(fetched, recursive: true);
        Directory.CreateDirectory(fetched);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(fetched, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            foreach (var file in Files)
                await File.WriteAllBytesAsync(Path.Combine(fetched, file), await ReadAsync(AddressOf(version, file), cancel), cancel);
            var release = HostRelease.Read(Path.Combine(fetched, "images.json"), trust);
            if (release.Version != version)
                throw new HostSettingsException($"{AddressOf(version, "images.json")} is the image list of release {release.Version}, not of {version}.");
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            Directory.Move(fetched, folder);
            return release;
        }
        finally
        {
            if (Directory.Exists(fetched)) Directory.Delete(fetched, recursive: true);
        }
    }

    /// <summary>The <c>images.json</c> of a release fetched before, in <see cref="FolderOf"/>.</summary>
    public string ImagesOf(string version) => Path.Combine(FolderOf(version), "images.json");

    /// <summary>The address of one file of the release.</summary>
    public string AddressOf(string version, string file) => $"{baseAddress.TrimEnd('/')}/dbdatakit/v{version}/{file}";

    private async Task<byte[]> ReadAsync(string address, CancellationToken cancel)
    {
        var uri = new Uri(address);
        if (uri.IsFile)
        {
            if (!File.Exists(uri.LocalPath)) throw new HostSettingsException($"{address}: the release has no such file.");
            if (new FileInfo(uri.LocalPath).Length > MaxFileBytes) throw new HostSettingsException($"{address} is larger than the {MaxFileBytes} bytes a release's file has.");
            return await File.ReadAllBytesAsync(uri.LocalPath, cancel);
        }
        var client = http ?? Shared.Value;
        try
        {
            using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancel);
            if (!response.IsSuccessStatusCode)
                throw new HostSettingsException($"{address} answered {(int)response.StatusCode} {response.ReasonPhrase}: the release or its file is not there.");
            await using var stream = await response.Content.ReadAsStreamAsync(cancel);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancel)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > MaxFileBytes) throw new HostSettingsException($"{address} is larger than the {MaxFileBytes} bytes a release's file has.");
            }
            return buffer.ToArray();
        }
        catch (HttpRequestException e)
        {
            throw new HostSettingsException($"The host could not fetch {address}: {e.Message}", e);
        }
        catch (TaskCanceledException e) when (!cancel.IsCancellationRequested)
        {
            throw new HostSettingsException($"The host could not fetch {address}: it did not answer within {client.Timeout.TotalSeconds:0} seconds.", e);
        }
    }

    // one client for the host's process; GitHub's release downloads redirect to its storage, which HttpClient follows
    private static readonly Lazy<HttpClient> Shared = new(() =>
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("dbdatakit-host");
        return client;
    });
}
