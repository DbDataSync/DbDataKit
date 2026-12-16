using System.Buffers.Binary;
using System.Text;

namespace DbDataKit.Kerberos;

/// <summary>One key of a keytab: the principal's name parts and realm, its key version number and its encryption type.</summary>
public sealed record KeytabEntry(string Realm, string[] Components, uint KeyVersion, int EncryptionType, byte[] Key, uint NameType = 1)
{
    public string Principal => string.Join("/", Components) + "@" + Realm;
}

/// <summary>
/// MIT's keytab file, version 0x502, the format <c>kinit -k</c>, GSSAPI acceptors (<c>KRB5_KTNAME</c>) and .NET's Negotiate handler on Linux read:
/// a version, then each entry as a length and the entry, every number big-endian. Each entry writes the 32-bit key version after its key, so a
/// version above 255 is kept.
/// </summary>
public static class Keytab
{
    public static byte[] Write(IEnumerable<KeytabEntry> entries, DateTimeOffset written)
    {
        var file = new MemoryStream();
        file.Write([0x05, 0x02]);
        foreach (var entry in entries)
        {
            var body = new MemoryStream();
            WriteUInt16(body, (ushort)entry.Components.Length);
            WriteCounted(body, Encoding.UTF8.GetBytes(entry.Realm));
            foreach (var component in entry.Components) WriteCounted(body, Encoding.UTF8.GetBytes(component));
            WriteUInt32(body, entry.NameType);
            WriteUInt32(body, (uint)written.ToUnixTimeSeconds());
            body.WriteByte((byte)entry.KeyVersion);
            WriteUInt16(body, (ushort)entry.EncryptionType);
            WriteCounted(body, entry.Key);
            WriteUInt32(body, entry.KeyVersion);
            var bytes = body.ToArray();
            var size = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(size, bytes.Length);
            file.Write(size);
            file.Write(bytes);
        }
        return file.ToArray();
    }

    public static List<KeytabEntry> Read(byte[] file)
    {
        if (file.Length < 2 || file[0] != 0x05 || file[1] != 0x02) throw new InvalidDataException("Not a keytab of version 0x502.");
        var entries = new List<KeytabEntry>();
        var at = 2;
        while (at + 4 <= file.Length)
        {
            var size = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at));
            at += 4;
            if (size <= 0)
            {
                // a hole left by a deleted entry
                at += -size;
                continue;
            }
            var end = at + size;
            var count = ReadUInt16(file, ref at);
            var realm = ReadCounted(file, ref at);
            var components = new string[count];
            for (var i = 0; i < count; i++) components[i] = Encoding.UTF8.GetString(ReadCounted(file, ref at));
            var nameType = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
            at += 8; // name type, then the time it was written
            uint version = file[at++];
            var type = ReadUInt16(file, ref at);
            var key = ReadCounted(file, ref at);
            if (at + 4 <= end) version = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
            entries.Add(new KeytabEntry(Encoding.UTF8.GetString(realm), components, version, type, key, nameType));
            at = end;
        }
        return entries;
    }

    private static void WriteUInt16(Stream stream, ushort value)
    {
        Span<byte> bytes = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void WriteUInt32(Stream stream, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void WriteCounted(Stream stream, byte[] value)
    {
        WriteUInt16(stream, (ushort)value.Length);
        stream.Write(value);
    }

    private static ushort ReadUInt16(byte[] file, ref int at)
    {
        var value = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(at));
        at += 2;
        return value;
    }

    private static byte[] ReadCounted(byte[] file, ref int at)
    {
        var length = ReadUInt16(file, ref at);
        var value = file.AsSpan(at, length).ToArray();
        at += length;
        return value;
    }
}
