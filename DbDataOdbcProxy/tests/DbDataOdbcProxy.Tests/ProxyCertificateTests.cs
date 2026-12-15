using DbDataKit.Hosting.Certificates;
using DbDataKit.Hosting.Startup;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;

namespace DbDataOdbcProxy.Tests;

/// <summary>The proxy's certificate: its password is in the proxy's own secret store, never in a file.</summary>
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
}
