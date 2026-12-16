using System.Buffers.Binary;
using System.Security.Cryptography;

namespace DbDataKit.Kerberos;

/// <summary>
/// Encryption of a Kerberos message part with an AES key (RFC 3962 on RFC 3961's simplified profile): a random 16-byte confounder before the
/// plaintext, AES in CBC mode with ciphertext stealing and a zero vector under Ke, and the first 12 bytes of HMAC-SHA1 of the confounder and the
/// plaintext under Ki. Ke and Ki are derived from the key for each key usage (RFC 4120, 7.5.1: 1 for the pre-authentication timestamp, 3 for the
/// encrypted part of an AS reply).
/// </summary>
internal static class AesCts
{
    private const int Block = 16;
    private const int MacLength = 12;

    public static byte[] Encrypt(byte[] key, int usage, ReadOnlySpan<byte> plaintext)
    {
        var (ke, ki) = UsageKeys(key, usage);
        var data = new byte[Block + plaintext.Length];
        RandomNumberGenerator.Fill(data.AsSpan(0, Block));
        plaintext.CopyTo(data.AsSpan(Block));
        var cipher = CtsEncrypt(ke, data);
        var mac = HMACSHA1.HashData(ki, data);
        var result = new byte[cipher.Length + MacLength];
        cipher.CopyTo(result, 0);
        Array.Copy(mac, 0, result, cipher.Length, MacLength);
        return result;
    }

    /// <summary>The plaintext, or null when the checksum does not match (another key, or a changed message).</summary>
    public static byte[]? Decrypt(byte[] key, int usage, ReadOnlySpan<byte> message)
    {
        if (message.Length < Block + MacLength) return null;
        var (ke, ki) = UsageKeys(key, usage);
        var data = CtsDecrypt(ke, message[..^MacLength].ToArray());
        var mac = HMACSHA1.HashData(ki, data);
        if (!CryptographicOperations.FixedTimeEquals(mac.AsSpan(0, MacLength), message[^MacLength..])) return null;
        return data[Block..];
    }

    private static (byte[] Ke, byte[] Ki) UsageKeys(byte[] key, int usage)
    {
        var constant = new byte[5];
        BinaryPrimitives.WriteInt32BigEndian(constant, usage);
        constant[4] = 0xAA;
        var ke = KerberosKeys.Derive(key, constant, key.Length);
        constant[4] = 0x55;
        var ki = KerberosKeys.Derive(key, constant, key.Length);
        return (ke, ki);
    }

    /// <summary>
    /// CBC with ciphertext stealing as Kerberos uses it (RFC 3962, 5): a message of one block is that block encrypted; a longer one is CBC over the
    /// message padded with zeros, then the last two blocks are swapped and the final one cut to the length of the message's last part.
    /// </summary>
    internal static byte[] CtsEncrypt(byte[] key, byte[] plaintext)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        if (plaintext.Length == Block) return aes.EncryptEcb(plaintext, PaddingMode.None);
        if (plaintext.Length < Block) throw new ArgumentException("A message to encrypt is at least one block.", nameof(plaintext));
        var blocks = (plaintext.Length + Block - 1) / Block;
        var lastLength = plaintext.Length - (blocks - 1) * Block;
        var padded = new byte[blocks * Block];
        plaintext.CopyTo(padded, 0);
        var cbc = aes.EncryptCbc(padded, new byte[Block], PaddingMode.None);
        var result = new byte[plaintext.Length];
        Array.Copy(cbc, 0, result, 0, (blocks - 2) * Block);
        Array.Copy(cbc, (blocks - 1) * Block, result, (blocks - 2) * Block, Block);
        Array.Copy(cbc, (blocks - 2) * Block, result, (blocks - 1) * Block, lastLength);
        return result;
    }

    internal static byte[] CtsDecrypt(byte[] key, byte[] ciphertext)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        if (ciphertext.Length == Block) return aes.DecryptEcb(ciphertext, PaddingMode.None);
        if (ciphertext.Length < Block) throw new ArgumentException("An encrypted message is at least one block.", nameof(ciphertext));
        var blocks = (ciphertext.Length + Block - 1) / Block;
        var lastLength = ciphertext.Length - (blocks - 1) * Block;
        // the block CBC wrote last, which stealing put second to last: decrypted, it is the last plaintext block, still XORed with the block before it
        var swapped = ciphertext.AsSpan((blocks - 2) * Block, Block).ToArray();
        var d = aes.DecryptEcb(swapped, PaddingMode.None);
        // the block CBC wrote second to last is the stolen part followed by the tail of d
        var previous = new byte[Block];
        ciphertext.AsSpan((blocks - 1) * Block, lastLength).CopyTo(previous);
        d.AsSpan(lastLength).CopyTo(previous.AsSpan(lastLength));
        var cbc = new byte[blocks * Block];
        Array.Copy(ciphertext, 0, cbc, 0, (blocks - 2) * Block);
        previous.CopyTo(cbc, (blocks - 2) * Block);
        swapped.CopyTo(cbc, (blocks - 1) * Block);
        var plain = aes.DecryptCbc(cbc, new byte[Block], PaddingMode.None);
        return plain.AsSpan(0, ciphertext.Length).ToArray();
    }
}
