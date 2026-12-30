using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DbDataKit.VmKeeper;

/// <summary>A vendor's published operating system image, pinned by its version and the SHA-256 of the file a VM's disk is backed by.</summary>
/// <param name="Os">The system, <see cref="OsSystems.FedoraCoreOs"/>.</param>
/// <param name="Version">The vendor's release.</param>
/// <param name="Platform">The vendor's platform the image is built for: <c>qemu</c> (a qcow2 image) or <c>hyperv</c> (a VHDX).</param>
/// <param name="Url">Where the vendor publishes it.</param>
/// <param name="Sha256">The SHA-256 of the image file the keeper uses, after decompression.</param>
/// <param name="Compression">How the download is compressed (<c>xz</c>, or <c>zip</c> holding the one image), or null when the download is the image itself.</param>
/// <param name="DownloadSha256">The SHA-256 of the compressed download, or null.</param>
public sealed record OsImage(
    [property: JsonPropertyName("os")] string Os,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("platform")] string Platform,
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("compression")] string? Compression,
    [property: JsonPropertyName("download_sha256")] string? DownloadSha256)
{
    /// <summary>The name the keeper gives the image file in its folder of images.</summary>
    public string FileName => $"{Os}-{Version}-{Platform}.{(Platform == OsImagePlatforms.HyperV ? "vhdx" : "img")}";
}

/// <summary>The vendors' platforms whose images the keeper boots, one per kind of virtualization.</summary>
public static class OsImagePlatforms
{
    /// <summary>QEMU's image (qcow2), booted by <see cref="QemuVirtualMachines"/>.</summary>
    public const string Qemu = "qemu";

    /// <summary>Hyper-V's image (VHDX), booted by <see cref="HyperVVirtualMachines"/>.</summary>
    public const string HyperV = "hyperv";
}

/// <summary>
/// The pinned images (<c>os-images.json</c>, built into the library): the only images the keeper boots, so a VM never runs a release nobody checked.
/// Design: docs/vm-keeper.md#the-operating-system-images
/// </summary>
public static class OsImages
{
    private static readonly Lazy<IReadOnlyList<OsImage>> Pinned = new(Load);

    /// <summary>Every pinned image.</summary>
    public static IReadOnlyList<OsImage> All => Pinned.Value;

    /// <summary>The pinned image of <paramref name="os"/> at <paramref name="version"/>, or a <see cref="VmKeeperException"/> naming the pinned versions.</summary>
    public static OsImage Find(string os, string version, string platform = OsImagePlatforms.Qemu) => Find(All, os, version, platform);

    /// <summary>The image of <paramref name="os"/> at <paramref name="version"/> among <paramref name="pinned"/>.</summary>
    public static OsImage Find(IReadOnlyList<OsImage> pinned, string os, string version, string platform = OsImagePlatforms.Qemu)
    {
        OsSystems.Check(os);
        return pinned.FirstOrDefault(i => i.Os == os && i.Version == version && i.Platform == platform)
            ?? throw new VmKeeperException($"{os} {version} is not a pinned image for {platform}; the pinned ones are {string.Join(", ", pinned.Where(i => i.Os == os && i.Platform == platform).Select(i => i.Version))}.");
    }

    /// <summary>
    /// Checks that <paramref name="file"/> is the pinned image: a file whose SHA-256 differs is refused naming both hashes, since the keeper boots only
    /// what was pinned.
    /// </summary>
    public static void Check(OsImage image, string file)
    {
        if (!File.Exists(file)) throw new VmKeeperException($"{file}: the image of {image.Os} {image.Version} is not there.");
        using var stream = File.OpenRead(file);
        var actual = Convert.ToHexStringLower(SHA256.HashData(stream));
        if (actual != image.Sha256)
            throw new VmKeeperException($"{file} is not the pinned image of {image.Os} {image.Version}: its SHA-256 is {actual}, the pin's is {image.Sha256}.");
    }

    private static IReadOnlyList<OsImage> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("os-images.json")
            ?? throw new InvalidOperationException("os-images.json is not built into DbDataKit.VmKeeper.");
        using var document = JsonDocument.Parse(stream);
        var images = document.RootElement.GetProperty("images").Deserialize<List<OsImage>>()
            ?? throw new InvalidOperationException("os-images.json has no images.");
        foreach (var image in images) OsSystems.Check(image.Os);
        return images;
    }
}

/// <summary>
/// The operating system the keeper boots, Fedora CoreOS, and what its image needs from the keeper. The record of a VM and the pins name the system,
/// so a VM's folder says what it runs. Design: docs/vm-keeper.md#the-operating-system
/// </summary>
public static class OsSystems
{
    /// <summary>Fedora CoreOS, stable stream.</summary>
    public const string FedoraCoreOs = "fedora-coreos";

    /// <summary>Every system the keeper knows.</summary>
    public static readonly IReadOnlyList<string> All = [FedoraCoreOs];

    /// <summary>Refuses a system the keeper does not know, naming the ones it does.</summary>
    public static void Check(string os)
    {
        if (!All.Contains(os)) throw new VmKeeperException($"'{os}' is not an operating system the keeper boots; it boots {string.Join(" and ", All)}.");
    }

    /// <summary>The QEMU firmware configuration item the system's Ignition reads its configuration from.</summary>
    public const string IgnitionFirmwareItem = "opt/com.coreos/config";

    /// <summary>
    /// The units that would update the system in place, which the keeper turns off: an upgrade is the keeper's swap of the image, so the data disk
    /// always sits under a release that was pinned and tested.
    /// </summary>
    public static IReadOnlyList<string> SelfUpdateUnits { get; } = ["zincati.service"];
}

/// <summary>A refusal of the keeper, with the reason in words.</summary>
public class VmKeeperException : Exception
{
    public VmKeeperException(string message) : base(message) { }

    public VmKeeperException(string message, Exception inner) : base(message, inner) { }

    /// <summary>
    /// The channel closed after the command started and before its exit code came, so whether it ran to its end is not known (the VM stopped, or
    /// the host that served the channel stopped, as a host does when it hands over).
    /// </summary>
    public bool CommandEndUnknown { get; init; }
}

/// <summary>The keeper's channel cannot listen on its port.</summary>
public sealed class VmChannelListenException : VmKeeperException
{
    public VmChannelListenException(string message) : base(message) { }

    public VmChannelListenException(string message, Exception inner) : base(message, inner) { }
}
