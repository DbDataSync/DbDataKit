using System.Buffers.Binary;
using System.Text;

namespace DbDataKit.VmKeeper;

/// <summary>
/// A fixed-size VHD: the disk's bytes as they are, followed by a footer of 512 bytes that describes them (Microsoft's Virtual Hard Disk Image Format
/// Specification). Hyper-V attaches it like any virtual disk, so the seed disk's tar archive becomes a VHD without being copied or rewritten.
/// Design: docs/vm-keeper.md#the-seed-disk
/// </summary>
public static class FixedVhd
{
    /// <summary>The size of the footer.</summary>
    public const int FooterSize = 512;

    private static readonly DateTime Epoch = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// Turns the raw disk <paramref name="raw"/>, whose size is a whole number of 512-byte sectors, into the fixed VHD <paramref name="vhd"/> by moving it
    /// there and adding the footer.
    /// </summary>
    public static void Make(string raw, string vhd, DateTime? now = null, Guid? id = null)
    {
        var size = new FileInfo(raw).Length;
        if (size == 0 || size % 512 != 0) throw new VmKeeperException($"{raw} is {size} bytes, not a whole number of 512-byte sectors, so it is no disk.");
        File.Move(raw, vhd, overwrite: true);
        using var stream = new FileStream(vhd, FileMode.Append, FileAccess.Write);
        stream.Write(Footer(size, now ?? DateTime.UtcNow, id ?? Guid.NewGuid()));
    }

    /// <summary>The footer of a fixed VHD of <paramref name="size"/> bytes.</summary>
    public static byte[] Footer(long size, DateTime now, Guid id)
    {
        var footer = new byte[FooterSize];
        var span = footer.AsSpan();
        Encoding.ASCII.GetBytes("conectix").CopyTo(span);
        BinaryPrimitives.WriteUInt32BigEndian(span[8..], 2);                       // features: reserved, always set
        BinaryPrimitives.WriteUInt32BigEndian(span[12..], 0x00010000);             // format version 1.0
        BinaryPrimitives.WriteUInt64BigEndian(span[16..], ulong.MaxValue);         // data offset: none, a fixed disk
        BinaryPrimitives.WriteUInt32BigEndian(span[24..], (uint)(now - Epoch).TotalSeconds);
        Encoding.ASCII.GetBytes("dbdk").CopyTo(span[28..]);                        // creator application
        BinaryPrimitives.WriteUInt32BigEndian(span[32..], 0x00010000);             // creator version
        Encoding.ASCII.GetBytes("Wi2k").CopyTo(span[36..]);                        // creator host OS
        BinaryPrimitives.WriteUInt64BigEndian(span[40..], (ulong)size);            // original size
        BinaryPrimitives.WriteUInt64BigEndian(span[48..], (ulong)size);            // current size
        var (cylinders, heads, sectors) = Geometry(size / 512);
        BinaryPrimitives.WriteUInt16BigEndian(span[56..], cylinders);
        span[58] = heads;
        span[59] = sectors;
        BinaryPrimitives.WriteUInt32BigEndian(span[60..], 2);                      // disk type: fixed
        // the unique id is a GUID in the byte order the specification gives
        id.TryWriteBytes(span[68..84], bigEndian: true, out _);
        uint sum = 0;
        foreach (var b in footer) sum += b;
        BinaryPrimitives.WriteUInt32BigEndian(span[64..], ~sum);                   // checksum: one's complement of the bytes' sum, itself left out
        return footer;
    }

    /// <summary>The disk's cylinders, heads and sectors per track, computed as the specification's appendix does.</summary>
    private static (ushort Cylinders, byte Heads, byte Sectors) Geometry(long totalSectors)
    {
        totalSectors = Math.Min(totalSectors, 65535L * 16 * 255);
        long sectorsPerTrack, heads, cylinderTimesHeads;
        if (totalSectors >= 65535L * 16 * 63)
        {
            sectorsPerTrack = 255;
            heads = 16;
            cylinderTimesHeads = totalSectors / sectorsPerTrack;
        }
        else
        {
            sectorsPerTrack = 17;
            cylinderTimesHeads = totalSectors / sectorsPerTrack;
            heads = Math.Max((cylinderTimesHeads + 1023) / 1024, 4);
            if (cylinderTimesHeads >= heads * 1024 || heads > 16)
            {
                sectorsPerTrack = 31;
                heads = 16;
                cylinderTimesHeads = totalSectors / sectorsPerTrack;
            }
            if (cylinderTimesHeads >= heads * 1024)
            {
                sectorsPerTrack = 63;
                heads = 16;
                cylinderTimesHeads = totalSectors / sectorsPerTrack;
            }
        }
        return ((ushort)(cylinderTimesHeads / heads), (byte)heads, (byte)sectorsPerTrack);
    }
}
