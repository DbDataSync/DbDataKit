using System.Collections.Concurrent;
using System.Security.Cryptography;
using DbDataKit.Sandbox;

namespace DbDataKit.Apps.Bundling;

/// <summary>
/// Where an app build from a package store runs its bundler: in a container the sandbox launcher starts, reached through <paramref name="Launcher"/>.
/// When no launcher, or no container platform behind it, answers, <paramref name="Missing"/> decides: <see cref="SandboxMissing.Refuse"/> fails
/// the build with a message naming the setting <c>sandbox.missing</c>; <see cref="SandboxMissing.Allow"/> runs the bundler as a build ran before
/// the sandbox (a child process in a network namespace with no route, with a cleared environment), and the build's notes say it was
/// Unsandboxed (allowed).
/// <para>
/// The container gets the pinned Bun and the package store from the launcher's <c>shared</c> folder, read only, and the build's copy of the source
/// in the run's own folder, where Bun also writes the bundle. It has no network, and sees no other file of the machine.
/// </para>
/// Design: docs/apps.md#offline-builds-the-package-store-and-the-allow-list
/// </summary>
/// <param name="Launcher">The client of the sandbox launcher, from the service's <c>sandbox:</c> section.</param>
/// <param name="Missing">What the build does when the sandbox is unavailable.</param>
/// <param name="MemoryMb">The build's memory limit, swap included.</param>
/// <param name="Cpus">The build's CPU limit.</param>
/// <param name="Processes">The most processes and threads the build may have at once.</param>
/// <param name="Service">The service's name in a refusal ("This Workspace has no container platform for its sandbox ...").</param>
/// <param name="Runtime">The launcher's runtime the build runs in: an image with the C library Bun's Linux build needs (glibc).</param>
/// <remarks>The time limit is the request's; one over the launcher's ceiling is lowered to the ceiling, and the build's notes say so.</remarks>
public sealed record AppBuildSandbox(SandboxClient Launcher, SandboxMissing Missing, int MemoryMb, double Cpus, int Processes, string Service = "Workspace",
    string Runtime = "dotnet")
{
    /// <summary>The folder under the launcher's <c>shared</c> folder that holds the shared copies of Bun, one folder per program hash.</summary>
    public const string BunShares = "apps/bun";

    /// <summary>The folder under the launcher's <c>shared</c> folder that holds the shared package stores, one folder per digest of <c>store.json</c>.</summary>
    public const string StoreShares = "apps/package-store";

    // the hash of a Bun program by its path, size and time of change, so a build does not read the whole program again
    private static readonly ConcurrentDictionary<(string Path, long Length, DateTime Changed), string> ProgramHashes = new();

    /// <summary>The SHA-256 of the program at <paramref name="path"/>, in lower-case hexadecimal.</summary>
    internal static string ProgramHash(string path)
    {
        var info = new FileInfo(path);
        return ProgramHashes.GetOrAdd((info.FullName, info.Length, info.LastWriteTimeUtc), _ =>
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        });
    }

    /// <summary>
    /// Shares <paramref name="fill"/>'s files under <paramref name="path"/> once: a path that is shared already is used as it is, since a shared
    /// folder never changes. Two builds that share the same path at once both end with it shared.
    /// </summary>
    internal async Task<string> ShareOnceAsync(string path, Action<string> fill, CancellationToken cancel)
    {
        var shared = Path.Combine(Launcher.Root, "shared", path);
        if (Directory.Exists(shared)) return shared;
        await using var share = await Launcher.CreateShareAsync(path, cancel);
        fill(share.Folder);
        try
        {
            await share.SealAsync(cancel);
        }
        catch (SandboxRefusedException) when (Directory.Exists(shared))
        {
            // another build shared the same path between the check above and this seal; the folder holds the same files
        }
        return shared;
    }
}
