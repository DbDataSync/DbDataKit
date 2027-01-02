using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DbDataKit.Hosting.Startup;
using DbDataKit.Trust;

namespace DbDataKit.Host.Tests;

/// <summary>The key of the host's suite certificate is on the disk only wrapped under the host's master key.</summary>
public sealed class HostSuiteKeysTests : IDisposable
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private readonly string root = Directory.CreateTempSubdirectory("host-suite-key-").FullName;
    private readonly SuiteRoot suiteRoot = SuiteRoot.Create("suite-key-test", Now.AddDays(-1), LocalSuiteIssuer.TestDomain);
    private readonly SuiteAuthority authority;

    public HostSuiteKeysTests() => authority = suiteRoot.MakeAuthority(Now.AddDays(-1));

    public void Dispose()
    {
        authority.Dispose();
        suiteRoot.Dispose();
        Directory.Delete(root, recursive: true);
    }

    private HostSettings Settings() => new("fake", root, [new HostedService(SuiteServices.Runner, "runner@sha256:" + new string('1', 64), [7850])]);

    private async Task<string> KeepAsync(SuiteTrustFolder folder)
    {
        using var key = SuiteCredential.NewKey();
        using var certificate = authority.Issue(SuiteCredential.Request(key), SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Host, null, "h-1"), ["m1.example.com"], [], Now);
        await folder.KeepAsync(key, certificate, authority.Issuing, authority.Root, TestContext.Current.CancellationToken);
        return certificate.Thumbprint;
    }

    // the files of the host's folders that hold a private key in the clear
    private IEnumerable<string> ReadableKeys() =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Where(f => File.ReadAllText(f).Contains("PRIVATE KEY", StringComparison.Ordinal));

    // the credential as the folder reads it, after a signature its certificate verifies
    private static async Task<string> SignsAsync(SuiteTrustFolder folder)
    {
        using var credential = await folder.CredentialAsync(TestContext.Current.CancellationToken);
        using var key = ECDsa.Create();
        key.ImportFromPem(credential!.KeyPem());
        using var verifier = credential.Certificate.GetECDsaPublicKey()!;
        byte[] data = [1, 2, 3];
        Assert.True(verifier.VerifyData(data, key.SignData(data, HashAlgorithmName.SHA256), HashAlgorithmName.SHA256));
        return credential.Certificate.Thumbprint;
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task With_master_key_tpm_the_suite_key_is_wrapped_signs_and_renews_and_a_rotation_wraps_it_again()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("systemd-creds is on Linux");
        var settings = Settings();
        var creds = HostKeyTests.FakeCreds(Path.Combine(root, "creds"), tpm: true);
        HostMasterKey Master() => new(settings.KeyFolder, HostKeyProtection.Tpm, "host.yaml", creds);
        var master = Master();
        var folder = settings.SuiteTrust(master);

        // kept at the join, on a host that has made no master key yet
        var joined = await KeepAsync(folder);
        Assert.Empty(ReadableKeys());
        var file = Path.Combine(settings.KeyFolder, "suite", "key.json");
        Assert.True(File.Exists(file));
        Assert.False(File.Exists(Path.Combine(settings.KeyFolder, "suite", "key.pem")));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        Assert.Equal(joined, await SignsAsync(folder));

        // a renewal keeps the new key the same way
        var renewed = await KeepAsync(folder);
        Assert.Empty(ReadableKeys());
        Assert.Equal(renewed, await SignsAsync(settings.SuiteTrust(Master())));

        var before = File.ReadAllText(file);
        var result = await new HostKeyRotation(master, [], (_, _) => Task.FromResult(true), (_, done, _) => { done(); return Task.FromResult<string?>(null); })
        {
            Others = HostKeyRotation.HostRings(settings, master, signer: null),
        }.RunAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(result.Finished);
        Assert.Contains(result.Steps, s => s.Service == HostSuiteKeys.KeyPurpose && s.Rewrapped);
        Assert.Single(Directory.GetFiles(settings.KeyFolder, "*.key"));
        Assert.NotEqual(before, File.ReadAllText(file));
        Assert.Empty(ReadableKeys());
        // the host after the rotation, with only the new master key
        Assert.Equal(renewed, await SignsAsync(settings.SuiteTrust(Master())));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_suite_key_in_a_plain_file_is_refused_and_one_wrapped_under_another_master_key_says_so()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        var settings = Settings();
        var master = new HostMasterKey(settings.KeyFolder);
        var folder = settings.SuiteTrust(master);
        await KeepAsync(folder);

        var plain = Path.Combine(settings.KeyFolder, "suite", "key.pem");
        File.WriteAllText(plain, "a plain key");
        var refused = await Assert.ThrowsAsync<InvalidDataException>(() => folder.CredentialAsync(TestContext.Current.CancellationToken));
        Assert.Contains($"{plain} is a suite key in a plain file", refused.Message);
        Assert.Contains("Join again", refused.Message);
        File.Delete(plain);

        // the same folder under a master key of another host
        var other = new HostMasterKey(Path.Combine(root, "other"));
        other.Ensure();
        var unopened = await Assert.ThrowsAsync<InvalidDataException>(() => settings.SuiteTrust(other).CredentialAsync(TestContext.Current.CancellationToken));
        Assert.Contains("wrapped under a master key this host does not hold", unopened.Message);
    }
}
