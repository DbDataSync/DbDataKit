using System.Security.Cryptography;
using System.Text;

namespace DbDataKit.Kerberos;

/// <summary>
/// The AES keys of a Kerberos account from its password (RFC 3962, "string-to-key"), with no Kerberos library: PBKDF2-HMAC-SHA1 over the password
/// and the salt, then the derivation DK(key, "kerberos") of RFC 3961. An Active Directory user's salt is the realm in capitals followed by the
/// account's sAMAccountName (<see cref="ActiveDirectorySalt"/>); the KDC names the salt it uses when it asks for pre-authentication, and that one wins.
/// Only the AES types are made (<see cref="EncryptionTypes"/>).
/// </summary>
public static class KerberosKeys
{
    /// <summary>The iteration count of RFC 3962 when the KDC names none.</summary>
    public const int DefaultIterations = 4096;

    public static string ActiveDirectorySalt(string realm, string account) => realm.ToUpperInvariant() + account;

    public static byte[] StringToKey(int encryptionType, string password, string salt, int iterations = DefaultIterations)
    {
        var length = EncryptionTypes.KeyLength(encryptionType);
        var passwordBytes = Encoding.UTF8.GetBytes(password);
        var seed = Rfc2898DeriveBytes.Pbkdf2(passwordBytes, Encoding.UTF8.GetBytes(salt), iterations, HashAlgorithmName.SHA1, length);
        try
        {
            return Derive(seed, Encoding.ASCII.GetBytes("kerberos"), length);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(seed);
        }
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
