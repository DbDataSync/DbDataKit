using DbDataKit.Hosting.Certificates;
using DbDataKit.Hosting.Startup;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;

namespace DbDataOdbcProxy.Tests;

/// <summary>The proxy's certificate: its password is in the proxy's own secret store, and a password file of an earlier build moves there once.</summary>
public sealed class ProxyCertificateTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("proxy-cert-");

    public void Dispose() => _folder.Delete(recursive: true);

    private string PasswordFile => Path.Combine(_folder.FullName, DirectoryCertificate.PasswordFileName);

    private string? Stored()
    {
        using var value = new ProxySecretStore(SuiteServices.OdbcProxy64, _folder.FullName).Open()
            .TryResolveAsync(CertificateSecrets.Server.ToRef()).AsTask().GetAwaiter().GetResult();
        return value is { IsEmpty: false } ? value.RevealString() : null;
    }

    [Fact]
    public void The_first_start_keeps_the_password_in_the_store_and_no_file_holds_it()
    {
        using var first = ProxyServer.Certificate(SuiteServices.OdbcProxy64, _folder.FullName);
        using var second = ProxyServer.Certificate(SuiteServices.OdbcProxy64, _folder.FullName);

        Assert.Equal(first.Thumbprint, second.Thumbprint);
        Assert.False(File.Exists(PasswordFile));
        Assert.True(File.Exists(Path.Combine(SecretKeys.StoreDirectory(_folder.FullName), EncryptedFileSecretStore.FileName)));
        Assert.False(string.IsNullOrEmpty(Stored()));
        Assert.True(ServerOwnedSecrets.Holds(CertificateSecrets.Server));   // kept out of any secrets listing
    }

    [Fact]
    public async Task A_password_file_of_an_earlier_build_moves_into_the_store_and_the_certificate_stays()
    {
        // what an earlier build left: the PFX and its password in a protected file beside it
        var identities = ProxyServer.Identities(SuiteServices.OdbcProxy64);
        var earlier = new CertificateProvider(new ProtectedPasswordFile(PasswordFile, identities));
        string thumbprint;
        using (var made = await earlier.LoadAsync(new CertificateOptions { Mode = CertificateMode.SelfSigned, Path = Path.Combine(_folder.FullName, DirectoryCertificate.PfxFileName) }, TestContext.Current.CancellationToken))
        {
            thumbprint = made.Thumbprint;
        }
        Assert.True(File.Exists(PasswordFile));
        Assert.True(new ProtectedPasswordFile(PasswordFile, identities).TryRead(out var password));

        var said = new List<string>();
        using var loaded = ProxyServer.Certificate(SuiteServices.OdbcProxy64, _folder.FullName, said.Add);

        Assert.Equal(thumbprint, loaded.Thumbprint);
        Assert.False(File.Exists(PasswordFile));
        Assert.Equal(password, Stored());
        Assert.Contains(said, line => line.Contains("into the secret store", StringComparison.Ordinal));
    }
}
