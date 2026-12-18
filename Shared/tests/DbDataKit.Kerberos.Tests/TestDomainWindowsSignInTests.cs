using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using DbDataKit.Identity;
using DbDataKit.State;
using DbDataKit.Testing;
using DbDataKit.Testing.State;
using DbDataKit.Web.Auth;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Kerberos.Tests;

/// <summary>
/// The identity home's Windows sign-in on Linux against testenv's Samba AD domain controller: the home accepts a person's Kerberos ticket for
/// <c>HTTP/app.dbkit.test</c> with the keytab of a Kerberos account that holds that SPN, reads the person's SID and groups from the directory with an
/// LDAP (GSSAPI) bind, and maps a role from a group; a person in no group but their primary one signs in too; an arcfour-hmac ticket is refused naming the
/// account setting. The browser is <see cref="NegotiateAuthentication"/> with the person's password, so the test process needs no ticket cache of its own.
/// </summary>
public sealed class TestDomainWindowsSignInTests : IAsyncLifetime
{
    private const string Server = "gw-1";
    private static readonly AuthProduct Product = new("DbDataHomeWindowsTest", "identity invite");

    private readonly TestStateDatabases _states = new();
    private StateDatabase _database = null!;
    private WebApplication? _home;
    private string _homeUrl = "";

    public ValueTask InitializeAsync()
    {
        _database = _states.Open("state.db", IdentityHomeState.Modules);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (_home is not null) await _home.DisposeAsync();
        _states.Dispose();
    }

    /// <summary>The domain controller by the name its LDAP SPN carries, on the port testenv publishes; a skip (a failure when the domain is required) naming how to reach it.</summary>
    private static string LdapServer()
    {
        var name = TestDomain.Variable("DC_NAME");
        var port = new Uri(TestDomain.Variable("LDAP")).Port;
        try
        {
            using var probe = new TcpClient();
            probe.Connect(name, port);
        }
        catch (SocketException ex)
        {
            var why = $"name the test domain's controller in /etc/hosts (127.0.0.1 {name}) so its LDAP SPN matches: {name}:{port} does not answer ({ex.SocketErrorCode})";
            if (TestDomain.Required) throw new InvalidOperationException(why, ex);
            Assert.Skip(why);
        }
        return $"{name}:{port}";
    }

    private async Task<WindowsSignInOnLinux> StartHomeAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the Windows sign-in on Linux");
        MitTools.Require("kinit");
        var ldap = LdapServer();
        var store = new MemorySecrets();
        var accounts = new KerberosAccounts("gateway", store, store);
        await accounts.SetAsync(new KerberosAccountRequest("web", TestDomain.ServiceAccount, TestDomain.Domain, [TestDomain.Kdc], ["HTTP/" + TestDomain.SpnHost]),
            TestDomain.Password, new KerberosActor("person", "admin"), _ => { }, CancellationToken.None);
        var linux = new WindowsSignInOnLinux("web", new KerberosProcessAccount.Source(accounts, KerberosActor.System("gateway"), _ => { }), [ldap]);

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddLogging();
        builder.AddIdentityHome(new IdentityHomeOptions(new Uri("https://" + TestDomain.SpnHost), null, _ => _database, _ => new KeySigningKeyProtector(RandomNumberGenerator.GetBytes(32)),
            Product, Windows: new WindowsUpstream(Linux: linux)));
        _home = builder.Build();
        _home.MapIdentityHome(_ => { });
        await _home.StartAsync();
        _homeUrl = _home.Urls.Single();
        // the home signs in as its account at its first sign-in; doing it here also points this process's Kerberos library at the test realm,
        // which the browser's side of these tests (TicketOf) needs
        Assert.Null(await linux.ProblemAsync(TestDomain.SpnHost, CancellationToken.None));
        return linux;
    }

    /// <summary>What a browser sends: the first Negotiate token for the home's SPN, made with the person's password.</summary>
    private static byte[] TicketOf(string user)
    {
        using var client = new NegotiateAuthentication(new NegotiateAuthenticationClientOptions
        {
            Package = "Negotiate",
            Credential = new NetworkCredential(user, TestDomain.Password, TestDomain.Realm),
            TargetName = "HTTP/" + TestDomain.SpnHost,
        });
        var token = client.GetOutgoingBlob(ReadOnlySpan<byte>.Empty, out var status);
        Assert.True(token is not null && status is NegotiateAuthenticationStatusCode.ContinueNeeded or NegotiateAuthenticationStatusCode.Completed, $"no ticket for {user}: {status}");
        return token!;
    }

    private async Task<HttpResponseMessage> SignInAsync(byte[] token)
    {
        using var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(_homeUrl) };
        using var request = new HttpRequestMessage(HttpMethod.Get, UpstreamSignIn.WindowsPath + "?returnUrl=" + Uri.EscapeDataString("/identity/authorize?client_id=x"));
        request.Headers.TryAddWithoutValidation("Authorization", "Negotiate " + Convert.ToBase64String(token));
        return await browser.SendAsync(request);
    }

    private UserRecord UserOf(string upn) =>
        new IdentityUserStore(_database).List().Single(u => u.Email is { } email && string.Equals(email, upn, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public async Task A_person_signs_in_with_a_kerberos_ticket_and_gets_the_role_their_group_maps_to()
    {
        await StartHomeAsync();
        var group = $"{TestDomain.Realm.Split('.')[0]}\\{TestDomain.Variable("GROUP")}";
        new HomeDirectory(_database).MapExternalGroup(ExternalSources.Windows, group, Server, ServerRole.Operator);

        // with no token the home asks for one
        using (var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(_homeUrl) })
        {
            var challenge = await browser.GetAsync(UpstreamSignIn.WindowsPath);
            Assert.Equal(HttpStatusCode.Unauthorized, challenge.StatusCode);
            Assert.Contains("Negotiate", challenge.Headers.WwwAuthenticate.ToString());
        }

        var token = TicketOf(TestDomain.User);
        // the ticket the domain issued is AES, for the home's SPN
        Assert.Equal(new NegotiateToken(NegotiateMechanism.Kerberos, EncryptionTypes.Aes256, "HTTP/" + TestDomain.SpnHost), NegotiateTokens.Inspect(token));
        var signedIn = await SignInAsync(token);
        Assert.True(signedIn.StatusCode == HttpStatusCode.Redirect, await signedIn.Content.ReadAsStringAsync());
        Assert.StartsWith(IdentityHome.SignInPath + "?returnUrl=", signedIn.Headers.Location!.OriginalString);

        var ana = UserOf($"{TestDomain.User}@{TestDomain.Domain}");
        var directory = new HomeDirectory(_database);
        var groups = directory.ExternalGroupsOf(ana.Id).Select(g => g.Group).ToList();
        Assert.Contains(group.ToLowerInvariant(), groups);
        Assert.Contains(groups, g => g.StartsWith("s-1-5-21-", StringComparison.Ordinal) && g.EndsWith("-513", StringComparison.Ordinal));   // Domain Users, her primary group
        Assert.True(directory.RolesOn(ana.Id, Server).Roles.HasFlag(ServerRole.Operator));
        // the SID is the credential that finds her again
        var credential = Assert.Single(new IdentityUserStore(_database).CredentialsOf(ana.Id), c => c.Method == CredentialMethods.Windows);
        Assert.Equal(ana.Id, new IdentityUserStore(_database).FindByCredential(CredentialMethods.Windows, credential.Subject)?.Id);
        Assert.StartsWith("S-1-5-21-", credential.Subject, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_person_in_no_group_but_their_primary_one_signs_in()
    {
        await StartHomeAsync();
        var lone = TestDomain.Variable("LONE_USER");
        var signedIn = await SignInAsync(TicketOf(lone));
        Assert.True(signedIn.StatusCode == HttpStatusCode.Redirect, await signedIn.Content.ReadAsStringAsync());

        var bo = UserOf($"{lone}@{TestDomain.Domain}");
        var groups = new HomeDirectory(_database).ExternalGroupsOf(bo.Id).Select(g => g.Group).ToList();
        Assert.Contains($"{TestDomain.Realm.Split('.')[0]}\\domain users".ToLowerInvariant(), groups);
        Assert.DoesNotContain($"{TestDomain.Realm.Split('.')[0]}\\{TestDomain.Variable("GROUP")}".ToLowerInvariant(), groups);
    }

    [Fact]
    public async Task An_rc4_ticket_ntlm_or_a_ticket_the_keys_do_not_open_is_refused_naming_what_to_change()
    {
        await StartHomeAsync();
        // a real sign-in first, so the home is ready and the refusal is the ticket's
        Assert.Equal(HttpStatusCode.Redirect, (await SignInAsync(TicketOf(TestDomain.User))).StatusCode);

        var rc4 = await SignInAsync(NegotiateTokensTests.SpnegoKerberos(EncryptionTypes.Rc4, "HTTP/" + TestDomain.SpnHost));
        Assert.Equal(HttpStatusCode.Forbidden, rc4.StatusCode);
        var page = WebUtility.HtmlDecode(await rc4.Content.ReadAsStringAsync());
        Assert.Contains("arcfour-hmac", page);
        Assert.Contains($"msDS-SupportedEncryptionTypes to 24 (AES-128 and AES-256) on the account {TestDomain.ServiceAccount}", page);

        var ntlm = await SignInAsync("NTLMSSP\0\x01\0\0\0"u8.ToArray());
        Assert.Equal(HttpStatusCode.Forbidden, ntlm.StatusCode);
        Assert.Contains("NTLM", WebUtility.HtmlDecode(await ntlm.Content.ReadAsStringAsync()));

        // an AES ticket the account's keys do not open: the handler's failure is the sign-in page too, not an error page
        var forged = await SignInAsync(NegotiateTokensTests.SpnegoKerberos(EncryptionTypes.Aes256, "HTTP/" + TestDomain.SpnHost));
        Assert.Equal(HttpStatusCode.Forbidden, forged.StatusCode);
        Assert.Contains("could not accept your browser's ticket", WebUtility.HtmlDecode(await forged.Content.ReadAsStringAsync()));
    }
}
