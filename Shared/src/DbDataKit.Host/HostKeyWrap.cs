using System.Security.Cryptography;

namespace DbDataKit.Host;

/// <summary>
/// How the host wraps a key it keeps on disk: AES-256-GCM under the key it derives from its master key for <paramref name="purpose"/>
/// (<see cref="HostMasterKey.ServiceKey"/>), as base64 of the nonce, the tag and the sealed bytes. Everything the host wraps under the master key goes
/// through here, and each purpose is one part of a rotation of the master key (<see cref="HostKeyRotation.HostRings"/>).
/// Design: docs/host-service.md#the-key-of-each-service
/// </summary>
internal sealed class HostKeyWrap(HostMasterKey master, string purpose)
{
    private const int NonceLength = 12;
    private const int TagLength = 16;

    /// <summary>Wraps <paramref name="plain"/> under the key in use.</summary>
    public string Wrap(ReadOnlySpan<byte> plain)
    {
        var key = master.ServiceKey(purpose);
        try { return WrapWith(plain, key); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>
    /// The plain bytes, opened with the key in use or, while a rotation runs, with the other one; null when neither opens it. The caller zeroes them.
    /// </summary>
    public byte[]? Unwrap(string wrapped)
    {
        foreach (var key in new[] { master.ServiceKey(purpose), master.OtherServiceKey(purpose) })
        {
            if (key is null) continue;
            try
            {
                if (TryOpen(wrapped, key) is { } plain) return plain;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
        return null;
    }

    /// <summary>
    /// The rotation's step for one value: <paramref name="wrapped"/> itself when it is under the new master key's key already, the value wrapped again
    /// under that key when it is under the old one, and null when neither opens it.
    /// </summary>
    public string? Rewrap(string wrapped)
    {
        var (to, from) = master.RewrapKeys(purpose);
        try
        {
            if (TryOpen(wrapped, to) is { } done)
            {
                CryptographicOperations.ZeroMemory(done);
                return wrapped;
            }
            if ((from is null ? null : TryOpen(wrapped, from)) is not { } plain) return null;
            try { return WrapWith(plain, to); }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(to);
            if (from is not null) CryptographicOperations.ZeroMemory(from);
        }
    }

    /// <summary>Writes <paramref name="text"/> beside <paramref name="path"/>, readable by root alone, and moves it over, so a stop never leaves half a file.</summary>
    public static void WriteFile(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".new";
        File.WriteAllText(temporary, text);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temporary, path, overwrite: true);
    }

    private static string WrapWith(ReadOnlySpan<byte> plain, byte[] key)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceLength);
        var sealedBytes = new byte[plain.Length];
        var tag = new byte[TagLength];
        using (var aes = new AesGcm(key, TagLength)) aes.Encrypt(nonce, plain, sealedBytes, tag);
        return Convert.ToBase64String([.. nonce, .. tag, .. sealedBytes]);
    }

    // the plain bytes when key opens wrapped, else null
    private static byte[]? TryOpen(string wrapped, byte[] key)
    {
        var bytes = Convert.FromBase64String(wrapped);
        var plain = new byte[bytes.Length - NonceLength - TagLength];
        try
        {
            using var aes = new AesGcm(key, TagLength);
            aes.Decrypt(bytes.AsSpan(0, NonceLength), bytes.AsSpan(NonceLength + TagLength), bytes.AsSpan(NonceLength, TagLength), plain);
            return plain;
        }
        catch (AuthenticationTagMismatchException)
        {
            // recovery: the caller tries the other key
            return null;
        }
    }
}
