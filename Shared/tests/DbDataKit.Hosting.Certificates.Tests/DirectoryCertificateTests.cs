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

        Assert.False(File.Exists(dir.File(DirectoryCertificate.PasswordFileName)));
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
    public async Task A_server_started_on_a_directory_with_the_old_password_file_moves_the_password_into_the_store_and_deletes_the_file()
    {
        using var dir = new TempDir();
        using var earlier = SelfSignedCertificateGenerator.Create(SelfSignedCertificateGenerator.Discover([], TimeProvider.System, 365));
        await File.WriteAllBytesAsync(dir.File(DirectoryCertificate.PfxFileName), earlier.Export(X509ContentType.Pfx, "earlier-password"), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(dir.File(DirectoryCertificate.PasswordFileName), "earlier-password\n", TestContext.Current.CancellationToken);
        var said = new List<string>();

        using var loaded = DirectoryCertificate.Load(dir.Path, StoreIn(dir.Path), said.Add);

        Assert.Equal(earlier.Thumbprint, loaded.Thumbprint); // the same certificate: what a console pinned still matches
        Assert.False(File.Exists(dir.File(DirectoryCertificate.PasswordFileName)));
        Assert.Equal("earlier-password", await StoredAsync(dir.Path));
        Assert.Contains(said, line => line.Contains(DirectoryCertificate.PasswordFileName, StringComparison.Ordinal) && line.Contains(DbDataKit.Secrets.CertificateSecrets.Server.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_old_file_wins_over_a_value_the_store_already_held_because_the_pfx_was_written_with_it()
    {
        using var dir = new TempDir();
        using (var value = Secrets.SecretValue.From("stale"))
            await StoreIn(dir.Path)().SetAsync(DbDataKit.Secrets.CertificateSecrets.Server, value, TestContext.Current.CancellationToken);
        using var earlier = SelfSignedCertificateGenerator.Create(SelfSignedCertificateGenerator.Discover([], TimeProvider.System, 365));
        await File.WriteAllBytesAsync(dir.File(DirectoryCertificate.PfxFileName), earlier.Export(X509ContentType.Pfx, "from-the-file"), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(dir.File(DirectoryCertificate.PasswordFileName), "from-the-file", TestContext.Current.CancellationToken);

        using var loaded = DirectoryCertificate.Load(dir.Path, StoreIn(dir.Path));

        Assert.Equal(earlier.Thumbprint, loaded.Thumbprint);
        Assert.Equal("from-the-file", await StoredAsync(dir.Path));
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
