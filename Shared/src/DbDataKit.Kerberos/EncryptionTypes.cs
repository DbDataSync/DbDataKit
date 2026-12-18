namespace DbDataKit.Kerberos;

/// <summary>
/// The Kerberos encryption types the suite makes keys for: the two AES types of RFC 3962. The arcfour-hmac type (23) is never made: its key is the
/// account's NT hash, which works as the password itself against anything that accepts NTLM.
/// </summary>
public static class EncryptionTypes
{
    /// <summary>aes128-cts-hmac-sha1-96</summary>
    public const int Aes128 = 17;

    /// <summary>aes256-cts-hmac-sha1-96</summary>
    public const int Aes256 = 18;

    /// <summary>arcfour-hmac, named only to say that it is refused.</summary>
    public const int Rc4 = 23;

    /// <summary>The types the suite asks for and keeps, strongest first.</summary>
    public static IReadOnlyList<int> Supported { get; } = [Aes256, Aes128];

    public static bool IsSupported(int type) => type is Aes256 or Aes128;

    /// <summary>The bits of AES-128 (8) and AES-256 (16) in an account's <c>msDS-SupportedEncryptionTypes</c> in Active Directory: 24 is both.</summary>
    public const int DirectoryAesBits = 0x18;

    /// <summary>The attribute of an Active Directory account that says which types the domain encrypts the account's tickets with.</summary>
    public const string DirectoryAttribute = "msDS-SupportedEncryptionTypes";

    /// <summary>The key's length in bytes.</summary>
    public static int KeyLength(int type) => type switch
    {
        Aes256 => 32,
        Aes128 => 16,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Only the AES types (17 and 18) are made."),
    };

    /// <summary>The name MIT's tools and krb5.conf use (<c>aes256-cts-hmac-sha1-96</c>), or the number for a type the suite does not make.</summary>
    public static string Name(int type) => type switch
    {
        Aes256 => "aes256-cts-hmac-sha1-96",
        Aes128 => "aes128-cts-hmac-sha1-96",
        Rc4 => "arcfour-hmac",
        _ => type.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>The type of a name <see cref="Name"/> gives, or null.</summary>
    public static int? Parse(string name) => name switch
    {
        "aes256-cts-hmac-sha1-96" => Aes256,
        "aes128-cts-hmac-sha1-96" => Aes128,
        _ => null,
    };
}
