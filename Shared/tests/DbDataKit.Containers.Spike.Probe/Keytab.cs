using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace DbDataKit.Containers.Spike.Probe;

/// <summary>
/// The AES keys of a Kerberos account from its password (RFC 3962, "string-to-key"), with no Kerberos library: PBKDF2-HMAC-SHA1 over the password
/// and the salt, then the derivation DK(key, "kerberos") of RFC 3961. An Active Directory user's salt is the realm in capitals followed by the
/// account's sAMAccountName (<see cref="ActiveDirectorySalt"/>). Only the AES types are made: the arcfour-hmac key is the account's NT hash, which a keytab
/// should never hold.
/// </summary>
internal static class KerberosKeys
{
    /// <summary>aes256-cts-hmac-sha1-96</summary>
    public const int Aes256 = 18;

    /// <summary>aes128-cts-hmac-sha1-96</summary>
    public const int Aes128 = 17;

    public const int DefaultIterations = 4096;

    public static string ActiveDirectorySalt(string realm, string account) => realm.ToUpperInvariant() + account;

    public static byte[] StringToKey(int encryptionType, string password, string salt, int iterations = DefaultIterations)
    {
        var length = encryptionType switch
        {
            Aes256 => 32,
            Aes128 => 16,
            _ => throw new ArgumentOutOfRangeException(nameof(encryptionType), encryptionType, "Only the AES types (17 and 18) are made."),
        };
        var seed = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), Encoding.UTF8.GetBytes(salt), iterations, HashAlgorithmName.SHA1, length);
        return Derive(seed, Encoding.ASCII.GetBytes("kerberos"), length);
    }

    /// <summary>
    /// DK(key, constant) for AES: the constant n-folded to one block, encrypted again and again with the key, the blocks joined and cut to the key's
    /// length. Encrypting one block with CBC-CTS and a zero vector is plain AES of that block.
    /// </summary>
    internal static byte[] Derive(byte[] key, byte[] constant, int length)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        var block = NFold(constant, 16);
        var result = new byte[length];
        for (var filled = 0; filled < length; filled += 16)
        {
            block = aes.EncryptEcb(block, PaddingMode.None);
            Array.Copy(block, 0, result, filled, Math.Min(16, length - filled));
        }
        return result;
    }

    /// <summary>
    /// n-fold (RFC 3961, 5.1): the input repeated, each copy rotated 13 bits further right, until the length is a multiple of the output's, then the
    /// output-sized pieces added with end-around carry. A port of MIT krb5's nfold.c, which works a byte at a time.
    /// </summary>
    internal static byte[] NFold(byte[] input, int outputBytes)
    {
        var inBytes = input.Length;
        int a = outputBytes, b = inBytes;
        while (b != 0) (a, b) = (b, a % b);
        var lcm = outputBytes * inBytes / a;
        var output = new byte[outputBytes];
        var carry = 0;
        for (var i = lcm - 1; i >= 0; i--)
        {
            var msbit = ((inBytes << 3) - 1 + ((inBytes << 3) + 13) * (i / inBytes) + ((inBytes - i % inBytes) << 3)) % (inBytes << 3);
            carry += (((input[(inBytes - 1 - (msbit >> 3)) % inBytes] << 8) | input[(inBytes - (msbit >> 3)) % inBytes]) >> ((msbit & 7) + 1)) & 0xff;
            carry += output[i % outputBytes];
            output[i % outputBytes] = (byte)carry;
            carry >>= 8;
        }
        if (carry != 0)
        {
            for (var i = outputBytes - 1; i >= 0; i--)
            {
                carry += output[i];
                output[i] = (byte)carry;
                carry >>= 8;
            }
        }
        return output;
    }
}

/// <summary>One key of a keytab: the principal's name parts and realm, its key version number and its encryption type.</summary>
internal sealed record KeytabEntry(string Realm, string[] Components, uint KeyVersion, int EncryptionType, byte[] Key, uint NameType = 1)
{
    public string Principal => string.Join("/", Components) + "@" + Realm;
}

/// <summary>
/// MIT's keytab file, version 0x502, the format <c>kinit -k</c>, GSSAPI acceptors (<c>KRB5_KTNAME</c>) and .NET's Negotiate handler on Linux read:
/// a version, then each entry as a length and the entry, every number big-endian. Each entry writes the 32-bit key version after its key, so a
/// version above 255 is kept.
/// </summary>
internal static class Keytab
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
