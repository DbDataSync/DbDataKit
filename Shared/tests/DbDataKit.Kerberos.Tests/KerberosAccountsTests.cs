using DbDataKit.Testing;
using System.Text.Json.Nodes;
using DbDataKit.Secrets;

namespace DbDataKit.Kerberos.Tests;

public class KerberosAccountsTests
{
    private const string Password = "Sentinel-Pw-7f3a9c";
    private static readonly KerberosActor Ana = new("person", "ana");

    private static (KerberosAccounts Accounts, MemorySecrets Store, List<KerberosAuditEntry> Audit) Make()
    {
        var store = new MemorySecrets();
        return (new KerberosAccounts("runner", store, store), store, []);
    }

    private static KerberosAccountRequest Request(FakeKdc kdc, params string[] spns) =>
        new("etl", kdc.Account, kdc.Realm.ToLowerInvariant(), [kdc.Address], spns);

    [Fact]
    public async Task An_account_made_from_its_password_holds_aes_keys_for_the_account_and_each_spn_at_the_domains_key_version()
    {
        await using var kdc = new FakeKdc("EXAMPLE.COM", "svc-etl", Password, keyVersion: 7, salt: "EXAMPLE.COMhost-renamed", passwordExpires: new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero));
        var (accounts, store, audit) = Make();
        var account = await accounts.SetAsync(Request(kdc, "HTTP/app.example.com"), Password, Ana, audit.Add, CancellationToken.None);

        Assert.Equal("svc-etl@EXAMPLE.COM", account.Principal);
        Assert.Equal(7u, account.KeyVersion);
        Assert.Equal([EncryptionTypes.Aes256, EncryptionTypes.Aes128], account.EncryptionTypes);
        Assert.Equal(new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero), account.PasswordExpires);
        Assert.Equal(1, kdc.SignIns);

        var keytab = Keytab.Read(Convert.FromBase64String(store.Values["dbdatakit:runner:kerberos:etl:keytab"]));
        Assert.Equal(["svc-etl@EXAMPLE.COM", "HTTP/app.example.com@EXAMPLE.COM", "svc-etl@EXAMPLE.COM", "HTTP/app.example.com@EXAMPLE.COM"], keytab.Select(e => e.Principal));
        Assert.All(keytab, e => Assert.Equal(7u, e.KeyVersion));
        Assert.DoesNotContain(keytab, e => e.EncryptionType == EncryptionTypes.Rc4);
        // the salt the KDC named, not the one Active Directory would make from the name
        Assert.Equal(KerberosKeys.StringToKey(EncryptionTypes.Aes256, Password, "EXAMPLE.COMhost-renamed"), keytab[0].Key);

        Assert.Equal(account.ToJson().ToJsonString(), (await accounts.GetAsync("etl", CancellationToken.None))!.ToJson().ToJsonString());
        Assert.Equal(["etl"], (await accounts.ListAsync(CancellationToken.None)).Select(a => a.Name));
        var entry = Assert.Single(audit);
        Assert.Equal((KerberosAccounts.SetVerb, "etl", "ok"), (entry.Verb, entry.Account, entry.Outcome));
    }

    [Fact]
    public async Task The_password_is_in_no_secret_no_audit_entry_and_no_answer()
    {
        await using var kdc = new FakeKdc("EXAMPLE.COM", "svc-etl", Password);
        var (accounts, store, audit) = Make();
        var api = new KerberosAccountsApi(accounts);
        var body = new JsonObject { ["account"] = "svc-etl", ["domain"] = "example.com", ["password"] = Password, ["kdcs"] = new JsonArray(kdc.Address), ["spns"] = new JsonArray("HTTP/app.example.com") };
        var answers = new List<string>
        {
            (await api.HandleAsync("PUT", ["etl"], body.ToJsonString(), Ana, audit.Add, CancellationToken.None)).Body.ToJsonString(),
            (await api.HandleAsync("GET", [], null, Ana, audit.Add, CancellationToken.None)).Body.ToJsonString(),
            (await api.HandleAsync("POST", ["etl", "check"], null, Ana, audit.Add, CancellationToken.None)).Body.ToJsonString(),
        };
        body["password"] = "wrong-" + Password;
        answers.Add((await api.HandleAsync("PUT", ["etl"], body.ToJsonString(), Ana, audit.Add, CancellationToken.None)).Body.ToJsonString());

        foreach (var text in answers.Concat(store.Values.Values).Concat(audit.Select(a => a.Detail ?? "")))
            Assert.DoesNotContain("Sentinel-Pw", text);
    }

    [Fact]
    public async Task A_wrong_password_an_unknown_account_and_an_account_without_aes_keys_each_say_so_and_store_nothing()
    {
        await using var kdc = new FakeKdc("EXAMPLE.COM", "svc-etl", Password);
        await using var rc4 = new FakeKdc("EXAMPLE.COM", "svc-old", Password, types: [EncryptionTypes.Rc4]);
        var (accounts, store, audit) = Make();

        var wrong = await Assert.ThrowsAsync<KerberosException>(() => accounts.SetAsync(Request(kdc), "not-it", Ana, audit.Add, CancellationToken.None));
        Assert.Equal(KdcErrors.PreauthFailed, wrong.Code);
        Assert.Contains("password of svc-etl@EXAMPLE.COM is not right", wrong.Message);

        var unknown = await Assert.ThrowsAsync<KerberosException>(() => accounts.SetAsync(Request(kdc) with { Account = "nobody" }, Password, Ana, audit.Add, CancellationToken.None));
        Assert.Contains("has no account nobody", unknown.Message);

        var old = await Assert.ThrowsAsync<KerberosException>(() => accounts.SetAsync(Request(rc4), Password, Ana, audit.Add, CancellationToken.None));
        Assert.Contains("has no AES key, only arcfour-hmac", old.Message);
        Assert.Contains("msDS-SupportedEncryptionTypes", old.Message);

        Assert.Empty(store.Values);
        Assert.All(audit, e => Assert.Equal("failed", e.Outcome));
        Assert.Equal(3, audit.Count);
    }

    [Fact]
    public async Task A_kdc_that_does_not_answer_is_named()
    {
        var (accounts, _, audit) = Make();
        var closed = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        closed.Start();
        var port = ((System.Net.IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();
        var ex = await Assert.ThrowsAsync<KerberosException>(() => accounts.SetAsync(new KerberosAccountRequest("etl", "svc-etl", "example.com", [$"127.0.0.1:{port}"], []), Password, Ana, audit.Add, CancellationToken.None));
        Assert.Null(ex.Code);
        Assert.Contains($"No KDC of EXAMPLE.COM answered: 127.0.0.1:{port}", ex.Message);
    }

    [Fact]
    public async Task A_check_reads_the_keytab_audited_and_says_when_the_password_changed_or_the_key_version_moved()
    {
        await using var kdc = new FakeKdc("EXAMPLE.COM", "svc-etl", Password, keyVersion: 4);
        var (accounts, _, audit) = Make();
        await accounts.SetAsync(Request(kdc), Password, Ana, audit.Add, CancellationToken.None);

        var good = await accounts.CheckAsync("etl", Ana, audit.Add, CancellationToken.None);
        Assert.True(good.Ok, good.Message);
        var read = audit.Last();
        Assert.Equal((KerberosAccounts.ReadVerb, "etl", "ok"), (read.Verb, read.Account, read.Outcome));
        Assert.Contains("\"purpose\":\"check\"", read.Detail);

        kdc.KeyVersion = 5;
        var moved = await accounts.CheckAsync("etl", Ana, audit.Add, CancellationToken.None);
        Assert.False(moved.Ok);
        Assert.Contains("now version 5 and the keytab's is 4", moved.Message);

        kdc.Password = "Changed-1";
        var changed = await accounts.CheckAsync("etl", Ana, audit.Add, CancellationToken.None);
        Assert.False(changed.Ok);
        Assert.Contains("password was changed after the keytab was made", changed.Message);
        Assert.Equal(3, audit.Count(e => e.Verb == KerberosAccounts.ReadVerb));
    }

    [Fact]
    public async Task A_kdc_that_names_no_key_version_is_refused_since_a_keytab_needs_one()
    {
        await using var kdc = new FakeKdc("EXAMPLE.COM", "svc-etl", Password, sendKeyVersion: false);
        var (accounts, store, audit) = Make();
        var ex = await Assert.ThrowsAsync<KerberosException>(() => accounts.SetAsync(Request(kdc), Password, Ana, audit.Add, CancellationToken.None));
        Assert.Contains("msDS-KeyVersionNumber", ex.Message);
        Assert.Empty(store.Values);
    }

    [Fact]
    public async Task Removing_an_account_removes_its_keytab_and_description()
    {
        await using var kdc = new FakeKdc("EXAMPLE.COM", "svc-etl", Password);
        var (accounts, store, audit) = Make();
        await accounts.SetAsync(Request(kdc), Password, Ana, audit.Add, CancellationToken.None);
        Assert.True(await accounts.DeleteAsync("etl", Ana, audit.Add, CancellationToken.None));
        Assert.Empty(store.Values);
        Assert.False(await accounts.DeleteAsync("etl", Ana, audit.Add, CancellationToken.None));
        Assert.Equal(KerberosAccounts.DeleteVerb, audit.Last().Verb);
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task The_files_of_a_sign_in_go_only_to_memory_backed_storage_readable_by_this_user_and_are_removed_after()
    {
        if (!OperatingSystem.IsLinux() || !MemoryBackedStorage.IsMemoryBacked(MemoryBackedStorage.DefaultRoot)) Assert.Skip("/dev/shm in memory is Linux's");
        await using var kdc = new FakeKdc("EXAMPLE.COM", "svc-etl", Password, keyVersion: 3);
        var (accounts, _, audit) = Make();
        await accounts.SetAsync(Request(kdc), Password, Ana, audit.Add, CancellationToken.None);

        var disk = Directory.CreateTempSubdirectory("kerberos-disk-");
        try
        {
            if (!MemoryBackedStorage.IsMemoryBacked(disk.FullName))
            {
                var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => accounts.OpenFilesAsync("etl", disk.FullName, Ana, "test", audit.Add, CancellationToken.None));
                Assert.Contains("not in memory", refused.Message);
            }
        }
        finally
        {
            disk.Delete(recursive: true);
        }

        string folder;
        using (var files = await accounts.OpenFilesAsync("etl", MemoryBackedStorage.DefaultRoot, KerberosActor.System("runner"), "sign-in", audit.Add, CancellationToken.None))
        {
            folder = files.Folder;
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(files.KeytabPath));
            Assert.Equal(3u, Keytab.Read(File.ReadAllBytes(files.KeytabPath)).First().KeyVersion);
            var config = File.ReadAllText(files.ConfigPath);
            Assert.Contains($"kdc = {kdc.Address}", config);
            Assert.Contains("permitted_enctypes = aes256-cts-hmac-sha1-96 aes128-cts-hmac-sha1-96", config);
            Assert.Equal("FILE:" + files.KeytabPath, files.Environment["KRB5_CLIENT_KTNAME"]);
        }
        Assert.False(Directory.Exists(folder));
        var read = audit.Last();
        Assert.Equal((KerberosAccounts.ReadVerb, "system", "ok"), (read.Verb, read.Actor.Kind, read.Outcome));
        Assert.Contains("\"purpose\":\"sign-in\"", read.Detail);
    }

    [Fact]
    public async Task A_description_of_another_version_is_refused_naming_the_secret()
    {
        var (accounts, store, _) = Make();
        store.Values["dbdatakit:runner:kerberos:etl:account"] = "{\"format\": \"kerberos-account/2\"}";
        var ex = await Assert.ThrowsAsync<FormatException>(() => accounts.GetAsync("etl", CancellationToken.None));
        Assert.Contains("dbdatakit:runner:kerberos:etl:account is in the format 'kerberos-account/2'; this version reads kerberos-account/1", ex.Message);
        Assert.Empty(await accounts.ListAsync(CancellationToken.None));
    }

    [Fact]
    public void An_accounts_secrets_are_the_services_own_so_the_secrets_call_and_its_overview_leave_them_out()
    {
        var (accounts, _, _) = Make();
        Assert.True(ServerOwnedSecrets.Holds(accounts.KeytabSecret("etl")));
        Assert.Contains("Kerberos accounts screen", ServerOwnedSecrets.HowToChange(accounts.KeytabSecret("etl"), "dbdatakit-runner"));
        var overview = SecretsOverview.Build("dbdatakit-runner", "store", [new SecretHeld(accounts.KeytabSecret("etl"), null), new SecretHeld(accounts.AccountSecret("etl"), null)], []);
        Assert.Empty((JsonArray)overview["unused"]!);
    }

    [Theory]
    [InlineData("etl", "DOMAIN\\svc", "corp.example.com", "account")]
    [InlineData("etl", "svc@corp.example.com", "corp.example.com", "account")]
    [InlineData("etl", "svc", "corp", "domain")]
    [InlineData("etl", "svc", "corp.example.com\n[realms]", "domain")]
    [InlineData("-etl", "svc", "corp.example.com", "name")]
    public void A_request_is_checked_before_any_kdc_is_asked(string name, string account, string domain, string named)
    {
        var problems = new KerberosAccountRequest(name, account, domain, [], []).Check();
        Assert.Contains(problems, p => p.Contains($"The {named}", StringComparison.Ordinal));
    }

    [Fact]
    public void A_kdc_or_spn_that_could_change_krb5_conf_is_refused()
    {
        var problems = new KerberosAccountRequest("etl", "svc", "corp.example.com", ["dc1 }\n[x]"], ["HTTP/app example"]).Check();
        Assert.Equal(2, problems.Count);
    }

    [Theory]
    [InlineData("dc1.corp.example.com", "dc1.corp.example.com", 88)]
    [InlineData("127.0.0.1:10088", "127.0.0.1", 10088)]
    [InlineData("[::1]:10088", "::1", 10088)]
    [InlineData("::1", "::1", 88)]
    public void A_kdc_is_a_host_and_a_port(string text, string host, int port) =>
        Assert.Equal((host, port), KdcClient.HostAndPort(text));
}
