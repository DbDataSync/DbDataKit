using System.Security.Cryptography.X509Certificates;
using DbDataKit.Secrets.Store;

namespace DbDataKit.Hosting.Certificates.Tests;

/// <summary>The certificate a server makes for itself keeps its password in the server's secret store, never in a file of its own.</summary>
public sealed class DirectoryCertificateTests
{
    private static Func<EncryptedFileSecretStore> StoreIn(string directory) =>
        () => new EncryptedFileSecretStore(SecretKeys.StoreDirectory(directory), SecretKeys.Open(directory));

    private static async Task<string?> StoredAsync(string directory)
    {
        using var held = await StoreIn(directory)().TryResolveAsync(DbDataKit.Secrets.CertificateSecrets.Server.ToRef());
        return held?.RevealString();
    }

    [Fact]
    public async Task A_server_with_no_certificate_makes_one_and_keeps_its_password_in_the_store_not_in_a_file()
    {
        using var dir = new TempDir();

        using var made = DirectoryCertificate.Load(dir.Path, StoreIn(dir.Path));

        var password = await StoredAsync(dir.Path);
        Assert.NotNull(password);
        using var reopened = X509CertificateLoader.LoadPkcs12FromFile(dir.File(DirectoryCertificate.PfxFileName), password);
        Assert.Equal(made.Thumbprint, reopened.Thumbprint);
        // the password is not written in the clear anywhere in the server's directory
        foreach (var file in Directory.EnumerateFiles(dir.Path, "*", SearchOption.AllDirectories))
            Assert.DoesNotContain(password, File.ReadAllText(file));

        using var again = DirectoryCertificate.Load(dir.Path, StoreIn(dir.Path));
        Assert.Equal(made.Thumbprint, again.Thumbprint);
    }

    [Fact]
    public void A_command_that_finds_no_certificate_opens_no_store()
    {
        using var dir = new TempDir();
        var opened = false;
        var (options, secrets, _) = DirectoryCertificate.Setup(dir.Path, () => { opened = true; return StoreIn(dir.Path)(); });

        Assert.False(File.Exists(options.Path));
        Assert.False(opened);
        Assert.Equal(DbDataKit.Secrets.CertificateSecrets.Server.ToString(), options.PasswordSecretName);
        Assert.NotNull(secrets);
        Assert.False(Directory.Exists(SecretKeys.StoreDirectory(dir.Path)));
    }
}
