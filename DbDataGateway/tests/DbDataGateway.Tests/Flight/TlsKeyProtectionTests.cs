using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using SelfSignedCertificateGenerator = DbDataKit.Hosting.Certificates.SelfSignedCertificateGenerator;
using DbDataKit.Security.Acl;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Server.Secrets;
using DbDataGateway.Server.Tls;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace DbDataGateway.Tests.Flight;

/// <summary>The generated PFX is protected with a password in the secret store, restricted, moved from an earlier version's password file and rotated.</summary>
public sealed class TlsKeyProtectionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dbgateway-tlskey-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private string Pfx => Path.Combine(_root, GatewayTls.SelfSignedFileName);

    private string PasswordFile => Pfx + GatewayTls.PasswordFileSuffix;

    private GatewayOptions Options(string? password = null) => new()
    {
        DataDirectory = _root,
        Tls = { Mode = TlsMode.SelfSigned, CertificatePassword = password },
    };

    private async Task<string?> StoredPasswordAsync()
    {
        using var held = await SecretsRuntime.OpenStore(Options(), _root).TryResolveAsync(DbDataKit.Secrets.CertificateSecrets.Server.ToRef());
        return held?.RevealString();
    }

    [Fact]
    public async Task Generated_pfx_is_not_openable_with_an_empty_password_and_opens_with_the_one_in_the_secret_store()
    {
        using var cert = GatewayTls.Load(Options(), _root, NullLogger.Instance)!;

        Assert.ThrowsAny<CryptographicException>(() => X509CertificateLoader.LoadPkcs12FromFile(Pfx, null));
        Assert.ThrowsAny<CryptographicException>(() => X509CertificateLoader.LoadPkcs12FromFile(Pfx, ""));

        var password = await StoredPasswordAsync();
        Assert.NotNull(password);
        Assert.True(password.Length >= 40, "the password is random and long");
        using var reopened = X509CertificateLoader.LoadPkcs12FromFile(Pfx, password);
        Assert.Equal(cert.Thumbprint, reopened.Thumbprint);
        Assert.False(File.Exists(PasswordFile), "no password sits in a file of its own");
    }

    [Fact]
    public async Task A_password_file_of_an_earlier_version_is_moved_into_the_secret_store_and_deleted()
    {
        Directory.CreateDirectory(_root);
        using var existing = DbDataKit.Hosting.Certificates.SelfSignedCertificateGenerator.Create(
            DbDataKit.Hosting.Certificates.SelfSignedCertificateGenerator.Discover([], TimeProvider.System, 825));
        File.WriteAllBytes(Pfx, existing.Export(X509ContentType.Pfx, "earlier-password"));
        new ProtectedPasswordFile(PasswordFile, GatewayAcl.KeyFileIdentities(GatewayHost.ServiceName)).Write("earlier-password");

        using var loaded = GatewayTls.Load(Options(), _root, NullLogger.Instance)!;

        Assert.Equal(existing.Thumbprint, loaded.Thumbprint); // the console's pin still matches
        Assert.False(File.Exists(PasswordFile));
        Assert.Equal("earlier-password", await StoredPasswordAsync());
    }

    [Fact]
    public void Pfx_is_mode_0600_on_unix()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes");
        if (OperatingSystem.IsWindows()) return; // unreachable after the skip; lets the platform analyzer see the guard
        using var cert = GatewayTls.Load(Options(), _root, NullLogger.Instance)!;
        Assert.Equal(AclHelper.DefaultFileMode, File.GetUnixFileMode(Pfx));
    }

    [Fact]
    public void Key_files_and_a_directory_the_gateway_creates_are_restricted_on_windows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows ACLs");
        Assert.False(Directory.Exists(_root));
        using var cert = GatewayTls.Load(Options(), _root, NullLogger.Instance)!;

        var identities = GatewayAcl.KeyFileIdentities("DbDataGateway");
        Assert.True(AclHelper.Verify(Pfx, identities).InSync, string.Join("; ", AclHelper.Verify(Pfx, identities).Drift));
        Assert.True(AclHelper.Verify(_root, identities).InSync, string.Join("; ", AclHelper.Verify(_root, identities).Drift));

        var acl = new FileSystemAclService();
        foreach (var path in new[] { Pfx, _root })
        {
            var observed = acl.Read(path)!;
            Assert.True(observed.InheritanceProtected, path);
            Assert.DoesNotContain(observed.Aces, a => a.Allow && IsBroadGroup(a.Sid));
            // The service identity (virtual account, even before the service exists) and Administrators have access.
            Assert.Contains(observed.Aces, a => a.Allow && a.Sid == DbDataKit.Hosting.WindowsService.ServiceSid.FromName("DbDataGateway"));
            Assert.Contains(observed.Aces, a => a.Allow && a.Sid == "S-1-5-32-544");
        }
    }

    private static bool IsBroadGroup(string sid) => sid is "S-1-5-32-545" or "S-1-1-0" or "S-1-5-11";

    [Fact]
    public async Task A_configured_certificate_password_keeps_working_and_no_password_file_is_written()
    {
        Directory.CreateDirectory(_root);
        using var existing = DbDataKit.Hosting.Certificates.SelfSignedCertificateGenerator.Create(
            DbDataKit.Hosting.Certificates.SelfSignedCertificateGenerator.Discover([], TimeProvider.System, 825));
        File.WriteAllBytes(Pfx, existing.Export(X509ContentType.Pfx, "old-config-password"));

        using var loaded = GatewayTls.Load(Options("old-config-password"), _root, NullLogger.Instance)!;

        Assert.Equal(existing.Thumbprint, loaded.Thumbprint);
        Assert.False(File.Exists(PasswordFile));
        Assert.Null(await StoredPasswordAsync());
    }

    [Fact]
    public void Certificate_is_rotated_before_it_expires()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var first = GatewayTls.Load(Options(), _root, NullLogger.Instance, time)!;
        using var again = GatewayTls.Load(Options(), _root, NullLogger.Instance, time)!;
        Assert.Equal(first.Thumbprint, again.Thumbprint);

        time.Advance(TimeSpan.FromDays(365 - 20)); // inside the 30 day renewal window
        Assert.True(GatewayTls.NeedsRotation(first, time));
        using var rotated = GatewayTls.Load(Options(), _root, NullLogger.Instance, time)!;

        Assert.NotEqual(first.Thumbprint, rotated.Thumbprint);
        Assert.True(rotated.NotAfter.ToUniversalTime() > first.NotAfter.ToUniversalTime());
        Assert.False(GatewayTls.NeedsRotation(rotated, time));
    }

    [Fact]
    public void Rotation_service_swaps_the_certificate_the_server_presents()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var options = Options();
        var holder = new GatewayOwnCertificate(() => GatewayTls.Manage(options, _root, NullLogger.Instance, time));
        holder.Load();
        var joined = false;
        var service = new DbDataKit.Web.Trust.ManagementCertificateUpkeep(holder.Management!, () => !joined, NullLogger.Instance, time);
        string before = holder.Current!.Thumbprint;

        Assert.False(service.Check()); // plenty of validity left
        Assert.Equal(before, holder.Current.Thumbprint);

        // once a console is paired, the console renews it: the gateway keeps the one it has, even inside the window
        time.Advance(TimeSpan.FromDays(340));
        joined = true;
        Assert.False(service.Check());
        Assert.Equal(before, holder.Current.Thumbprint);

        joined = false;
        Assert.True(service.Check());
        Assert.NotEqual(before, holder.Current.Thumbprint);
        Assert.False(service.Check()); // fresh certificate: nothing more to do
    }

    [Fact]
    public async Task A_lost_password_means_a_new_certificate_instead_of_a_failed_start()
    {
        using var first = GatewayTls.Load(Options(), _root, NullLogger.Instance)!;
        await SecretsRuntime.OpenStore(Options(), _root).DeleteAsync(DbDataKit.Secrets.CertificateSecrets.Server);
        using var second = GatewayTls.Load(Options(), _root, NullLogger.Instance)!;
        Assert.NotEqual(first.Thumbprint, second.Thumbprint);
        Assert.NotNull(await StoredPasswordAsync());
    }

    [Fact]
    public void The_self_signed_certificate_lasts_as_long_as_every_other_services()
    {
        var options = Options();
        using var cert = GatewayTls.Load(options, _root, NullLogger.Instance)!;
        var san = cert.Extensions.OfType<X509SubjectAlternativeNameExtension>().Single();
        Assert.Contains("::1", san.EnumerateIPAddresses().Select(i => i.ToString()));
        Assert.InRange((cert.NotAfter.ToUniversalTime() - DateTime.UtcNow).TotalDays, DbDataKit.Hosting.Certificates.CertificateOptions.DefaultValidityDays - 1, DbDataKit.Hosting.Certificates.CertificateOptions.DefaultValidityDays + 1);
        Assert.True(cert.HasPrivateKey);
    }
}

/// <summary><c>cert show|ensure|renew|check</c>.</summary>
public sealed class CertCliTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dbgateway-certcli-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private GatewayOptions Options(TlsMode mode = TlsMode.SelfSigned) => new() { DataDirectory = _root, Tls = { Mode = mode } };

    private static (int Code, string Out, string Error) Run(GatewayOptions options, string dir, params string[] args)
    {
        var console = new DbDataKit.Hosting.Cli.BufferConsole();
        int code = CertCli.Run(args, options, dir, console);
        return (code, console.OutWriter.ToString(), console.ErrorWriter.ToString());
    }

    [Fact]
    public void Show_never_creates_ensure_does_and_renew_replaces()
    {
        var options = Options();
        Assert.Equal(1, Run(options, _root, "show").Code);
        Assert.False(Directory.Exists(_root));

        var ensured = Run(options, _root, "ensure");
        Assert.Equal(0, ensured.Code);
        Assert.True(File.Exists(Path.Combine(_root, GatewayTls.SelfSignedFileName)));

        var shown = Run(options, _root, "show");
        Assert.Equal(0, shown.Code);
        Assert.Contains("Thumbprint", shown.Out);
        Assert.Equal(0, Run(options, _root, "check").Code);

        var renewed = Run(options, _root, "renew");
        Assert.Equal(0, renewed.Code);
        Assert.NotEqual(shown.Out, Run(options, _root, "show").Out);
    }

    [Fact]
    public void File_and_none_modes_are_handled_without_touching_anything()
    {
        Assert.Equal(1, Run(Options(TlsMode.None), _root, "show").Code);
        Assert.Equal(0, Run(Options(TlsMode.None), _root, "check").Code);

        Directory.CreateDirectory(_root);
        using var cert = SelfSignedCertificateGenerator.Create(SelfSignedCertificateGenerator.Discover([], TimeProvider.System, 825));
        string path = Path.Combine(_root, "supplied.pfx");
        File.WriteAllBytes(path, cert.Export(X509ContentType.Pfx, "pw"));
        var options = Options(TlsMode.File);
        options.Tls.CertificatePath = path;
        options.Tls.CertificatePassword = "pw";

        Assert.Contains(cert.Thumbprint, Run(options, _root, "show").Out);
        Assert.Equal(2, Run(options, _root, "renew").Code);
    }

    [Fact]
    public void Unknown_verb_prints_usage()
    {
        var result = Run(Options(), _root, "bogus");
        Assert.Equal(2, result.Code);
        Assert.Contains("cert <status|show|ensure|renew|check>", result.Error);
    }
}
