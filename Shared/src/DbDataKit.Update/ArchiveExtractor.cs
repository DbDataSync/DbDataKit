using DbDataKit.Files;

namespace DbDataKit.Update;

public sealed record ExtractionLimits(int MaxEntries = 100_000, long MaxTotalBytes = 4L * 1024 * 1024 * 1024);

/// <summary>Extraction through <see cref="ArchiveUnpacker"/>, its refusals reported as <see cref="VerificationFailure.UnsafeArchive"/>.</summary>
public static class ArchiveExtractor
{
    public static void Extract(string archivePath, string destDir, ExtractionLimits? limits = null)
    {
        var kind = ArchiveUnpacker.Detect(archivePath)
                   ?? throw new UpdateVerificationException(VerificationFailure.UnsafeArchive, "Unrecognised archive format.");
        Unpack(archivePath, kind, destDir, limits);
    }

    public static void ExtractZip(string zipPath, string destDir, ExtractionLimits? limits = null) => Unpack(zipPath, ArchiveKind.Zip, destDir, limits);

    private static void Unpack(string archive, ArchiveKind kind, string destDir, ExtractionLimits? limits)
    {
        var l = limits ?? new ExtractionLimits();
        try { ArchiveUnpacker.Unpack(archive, kind, destDir, new UnpackLimits(l.MaxTotalBytes, l.MaxEntries)); }
        catch (ArchiveRefusedException ex) { throw new UpdateVerificationException(VerificationFailure.UnsafeArchive, ex.Message, ex); }
    }
}
