using System.Security.Cryptography;

namespace DbDataKit.Trust.Tests;

public sealed class VaultSealKeyTests
{
    [Fact]
    public void A_seal_key_opens_only_with_the_request_s_key_and_for_its_zone()
    {
        var key = RandomNumberGenerator.GetBytes(VaultSealKey.Length);
        using var request = VaultSealKey.NewRequestKey();
        using var read = VaultSealKey.ReadRequest(Convert.ToBase64String(request.ExportSubjectPublicKeyInfo()));
        var wrapped = VaultSealKey.Wrap(key, "work", read);

        Assert.Equal(key, VaultSealKey.Unwrap(wrapped, request, "work"));
        using var other = VaultSealKey.NewRequestKey();
        Assert.ThrowsAny<CryptographicException>(() => VaultSealKey.Unwrap(wrapped, other, "work"));
        Assert.ThrowsAny<CryptographicException>(() => VaultSealKey.Unwrap(wrapped, request, "eu"));
        Assert.ThrowsAny<CryptographicException>(() => VaultSealKey.Unwrap(wrapped with { Zone = "eu" }, request, "eu"));
        Assert.Throws<ArgumentException>(() => VaultSealKey.ReadRequest("not a key"));
        using var small = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP384);
        Assert.Contains("P-256", Assert.Throws<ArgumentException>(() => VaultSealKey.ReadRequest(Convert.ToBase64String(small.ExportSubjectPublicKeyInfo()))).Message);
    }

    [Fact]
    public void A_seal_request_reads_back_and_refuses_one_that_names_nothing()
    {
        var request = new VaultSealRequest("work", "m1.example.com", "key");
        Assert.Equal(request, VaultSealRequest.Read(request.Text()));
        Assert.Throws<ArgumentException>(() => VaultSealRequest.Read("{}"));
        Assert.Throws<ArgumentException>(() => VaultSealRequest.Read("not json"));
    }
}
