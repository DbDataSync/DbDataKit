using DbDataKit.Testing;

namespace DbDataKit.Kerberos.Tests;

/// <summary>
/// Against testenv's Samba AD domain controller: an account made from its password signs in with MIT's <c>kinit -k</c> from the keytab the suite
/// wrote, and every read of the keytab is in the audit. The person <c>ana</c> has no SPN, which is the case MIT's <c>kvno</c> cannot answer: the
/// suite reads the key version from its own AS exchange.
/// </summary>
public class TestDomainTests
{
    private static readonly KerberosActor Admin = new("person", "admin");

    private static KerberosAccounts Accounts(MemorySecrets store) => new("runner", store, store);

    [Fact]
    public async Task Kinit_accepts_the_keytab_made_from_the_service_accounts_password_and_the_read_is_audited()
    {
        MitTools.Require("kinit", "klist");
        var store = new MemorySecrets();
        var accounts = Accounts(store);
        var audit = new List<KerberosAuditEntry>();
        var request = new KerberosAccountRequest("dbdatakit", TestDomain.ServiceAccount, TestDomain.Domain, [TestDomain.Kdc], [$"HTTP/{TestDomain.SpnHost}"]);
        var account = await accounts.SetAsync(request, TestDomain.Password, Admin, audit.Add, CancellationToken.None);
        Assert.Equal($"{TestDomain.ServiceAccount}@{TestDomain.Realm}", account.Principal);
        Assert.True(account.KeyVersion > 0);

        using (var files = await accounts.OpenFilesAsync("dbdatakit", MemoryBackedStorage.DefaultRoot, KerberosActor.System("runner"), "kinit", audit.Add, CancellationToken.None))
        {
            Assert.True(MemoryBackedStorage.IsMemoryBacked(files.KeytabPath));
            MitTools.Run("kinit", $"-k -t {files.KeytabPath} {account.Principal}", null, files.Environment);
            var tickets = MitTools.Run("klist", "-e", null, files.Environment);
            Assert.Contains($"krbtgt/{TestDomain.Realm}@{TestDomain.Realm}", tickets);
            Assert.Contains("aes256-cts-hmac-sha1-96", tickets);
            // the keytab's SPN entry carries the same key version as the domain's ticket for it
            var listed = MitTools.Run("klist", $"-k -e {files.KeytabPath}", null, files.Environment);
            Assert.Contains($"HTTP/{TestDomain.SpnHost}@{TestDomain.Realm} (aes256-cts-hmac-sha1-96)", listed);
            var kvno = MitTools.Run("kvno", $"HTTP/{TestDomain.SpnHost}@{TestDomain.Realm}", null, files.Environment);
            Assert.Contains($"kvno = {account.KeyVersion}", kvno);
        }

        var read = Assert.Single(audit, e => e.Verb == KerberosAccounts.ReadVerb);
        Assert.Equal(("dbdatakit", "ok", "runner"), (read.Account, read.Outcome, read.Actor.Id));
        Assert.True((await accounts.CheckAsync("dbdatakit", Admin, audit.Add, CancellationToken.None)).Ok);
        Assert.Equal(2, audit.Count(e => e.Verb == KerberosAccounts.ReadVerb));
    }

    [Fact]
    public async Task A_person_with_no_spn_gets_a_keytab_at_the_right_key_version_and_a_wrong_password_is_named()
    {
        MitTools.Require("kinit", "klist");
        var store = new MemorySecrets();
        var accounts = Accounts(store);
        var audit = new List<KerberosAuditEntry>();
        var request = new KerberosAccountRequest("person", TestDomain.User, TestDomain.Domain, [TestDomain.Kdc], []);

        var wrong = await Assert.ThrowsAsync<KerberosException>(() => accounts.SetAsync(request, TestDomain.Password + "-not", Admin, audit.Add, CancellationToken.None));
        Assert.Equal(KdcErrors.PreauthFailed, wrong.Code);

        var account = await accounts.SetAsync(request, TestDomain.Password, Admin, audit.Add, CancellationToken.None);
        using var files = await accounts.OpenFilesAsync("person", MemoryBackedStorage.DefaultRoot, Admin, "kinit", audit.Add, CancellationToken.None);
        MitTools.Run("kinit", $"-k -t {files.KeytabPath} {account.Principal}", null, files.Environment);
    }
}
