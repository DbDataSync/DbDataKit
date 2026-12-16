using System.Text;

namespace DbDataKit.Kerberos.Tests;

public class AesCtsTests
{
    private static byte[] Hex(string text) => Convert.FromHexString(text.Replace(" ", ""));

    private static readonly byte[] Chicken = Encoding.ASCII.GetBytes("chicken teriyaki");

    // RFC 3962, appendix B: AES-128 in CBC mode with ciphertext stealing, a zero vector, the key "chicken teriyaki"
    [Theory]
    [InlineData("4920776f756c64206c696b652074686520", "c6353568f2bf8cb4d8a580362da7ff7f97")]
    [InlineData("4920776f756c64206c696b65207468652047656e6572616c20476175277320", "fc00783e0efdb2c1d445d4c8eff7ed2297687268d6ecccc0c07b25e25ecfe5")]
    [InlineData("4920776f756c64206c696b65207468652047656e6572616c2047617527732043", "39312523a78662d5be7fcbcc98ebf5a897687268d6ecccc0c07b25e25ecfe584")]
    [InlineData("4920776f756c64206c696b65207468652047656e6572616c20476175277320436869636b656e2c20706c656173652c", "97687268d6ecccc0c07b25e25ecfe584b3fffd940c16a18c1b5549d2f838029e39312523a78662d5be7fcbcc98ebf5")]
    [InlineData("4920776f756c64206c696b65207468652047656e6572616c20476175277320436869636b656e2c20706c656173652c20", "97687268d6ecccc0c07b25e25ecfe5849dad8bbb96c4cdc03bc103e1a194bbd839312523a78662d5be7fcbcc98ebf5a8")]
    [InlineData("4920776f756c64206c696b65207468652047656e6572616c20476175277320436869636b656e2c20706c656173652c20616e6420776f6e746f6e20736f75702e", "97687268d6ecccc0c07b25e25ecfe58439312523a78662d5be7fcbcc98ebf5a84807efe836ee89a526730dbc2f7bc8409dad8bbb96c4cdc03bc103e1a194bbd8")]
    public void Ciphertext_stealing_gives_the_rfcs_vectors_both_ways(string plain, string cipher)
    {
        Assert.Equal(Hex(cipher), AesCts.CtsEncrypt(Chicken, Hex(plain)));
        Assert.Equal(Hex(plain), AesCts.CtsDecrypt(Chicken, Hex(cipher)));
    }

    [Theory]
    [InlineData(EncryptionTypes.Aes128, 0)]
    [InlineData(EncryptionTypes.Aes256, 1)]
    [InlineData(EncryptionTypes.Aes256, 37)]
    [InlineData(EncryptionTypes.Aes256, 100)]
    public void A_message_encrypted_for_a_usage_opens_with_that_usage_only(int type, int length)
    {
        var key = KerberosKeys.StringToKey(type, "Secret-1", "EXAMPLE.COMsvc");
        var plain = Enumerable.Range(0, length).Select(i => (byte)i).ToArray();
        var message = AesCts.Encrypt(key, 1, plain);
        Assert.Equal(16 + length + 12, message.Length);
        Assert.Equal(plain, AesCts.Decrypt(key, 1, message));
        Assert.Null(AesCts.Decrypt(key, 3, message));
        message[^1] ^= 1;
        Assert.Null(AesCts.Decrypt(key, 1, message));
    }

    [Fact]
    public void A_message_is_confounded_so_the_same_plaintext_never_encrypts_the_same()
    {
        var key = KerberosKeys.StringToKey(EncryptionTypes.Aes256, "Secret-1", "EXAMPLE.COMsvc");
        Assert.NotEqual(AesCts.Encrypt(key, 1, [1, 2, 3]), AesCts.Encrypt(key, 1, [1, 2, 3]));
    }
}
