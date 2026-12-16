using System.Net;
using DbDataKit.Kerberos;
using DbDataKit.Runner.Api;
using DbDataKit.State;
using DbDataKit.Testing;
using DbDataKit.Web.Trust;
using DbDataRunner.Server;

namespace DbDataRunner.Tests;

/// <summary>
/// The runner's Kerberos accounts over its management API, against a KDC in the test's process: an administrator makes one from its password, the
/// keytab is in the group's store and in no answer, the calls and every read of the keytab are in the runner's audit, the secrets call neither lists
/// nor writes the account's secrets, and only an administrator reaches it.
/// </summary>
public sealed class RunnerKerberosApiTests
{
    private const string Password = "kerb-p4ss-that-must-not-leak";

    [Fact]
    public async Task An_administrator_makes_checks_and_removes_an_account_and_each_step_and_read_is_audited()
    {
        await using var kdc = new FakeKdc("EXAMPLE.COM", "svc-etl", Password, keyVersion: 6);
        await using var h = new RunnerHarness();
        await h.StartAsync();

        var (status, body) = await h.CallAsync(HttpMethod.Put, "/api/v1/kerberos/accounts/etl", ServerRole.Admin,
            new { account = "svc-etl", domain = "example.com", password = Password, kdcs = new[] { kdc.Address }, spns = new[] { "HTTP/app.example.com" } });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(("svc-etl@EXAMPLE.COM", 6u), ((string)body!["principal"]!, (uint)body["key_version"]!));
        Assert.DoesNotContain(Password, body.ToJsonString());

        var (_, list) = await h.GetAsync("/api/v1/kerberos/accounts", ServerRole.Admin);
        Assert.Equal(["etl"], list!["accounts"]!.AsArray().Select(a => (string)a!["name"]!));
        var (_, check) = await h.CallAsync(HttpMethod.Post, "/api/v1/kerberos/accounts/etl/check", ServerRole.Admin);
        Assert.True((bool)check!["ok"]!, check.ToJsonString());

        // the account's secrets are the runner's own: the secrets call does not list them and will not write one
        var (_, names) = await h.GetAsync("/api/v1/secrets", ServerRole.Admin);
        Assert.DoesNotContain(names!["names"]!.AsArray(), n => ((string)n!).Contains(":kerberos:", StringComparison.Ordinal));
        var (refusedStatus, refused) = await h.CallAsync(HttpMethod.Put, $"/api/v1/secrets/{Uri.EscapeDataString("dbdatakit:runner:kerberos:etl:keytab")}", ServerRole.Admin, new { value = "AAAA" });
        Assert.Equal(HttpStatusCode.Conflict, refusedStatus);
        Assert.Contains("Kerberos accounts screen", (string)refused!["error"]!);

        Assert.Equal(HttpStatusCode.OK, (await h.CallAsync(HttpMethod.Delete, "/api/v1/kerberos/accounts/etl", ServerRole.Admin)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await h.GetAsync("/api/v1/kerberos/accounts/etl", ServerRole.Admin)).Status);

        var audit = h.Audit.Read(new AuditQuery(TargetKind: KerberosAccounts.TargetKind, Limit: 50));
        Assert.Equal([KerberosAccounts.DeleteVerb, KerberosAccounts.ReadVerb, KerberosAccounts.SetVerb], audit.Select(e => e.Entry.Verb));
        Assert.All(audit, e => Assert.Equal(("etl", "ada", AuditEvent.Ok), (e.Entry.TargetId, e.Entry.ActorId, e.Entry.Outcome)));
        Assert.All(audit, e => Assert.DoesNotContain(Password, e.Entry.Detail ?? ""));
    }

    [Fact]
    public async Task Only_an_administrator_reaches_the_accounts_and_a_kdcs_refusal_is_answered_in_its_words_and_audited()
    {
        await using var kdc = new FakeKdc("EXAMPLE.COM", "svc-etl", Password);
        await using var h = new RunnerHarness();
        await h.StartAsync();
        var body = new { account = "svc-etl", domain = "example.com", password = "wrong", kdcs = new[] { kdc.Address } };

        Assert.Equal(HttpStatusCode.Forbidden, (await h.CallAsync(HttpMethod.Put, "/api/v1/kerberos/accounts/etl", ServerRole.Operator, body)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.GetAsync("/api/v1/kerberos/accounts", ServerRole.Viewer)).Status);
        var (status, answer) = await h.CallAsync(HttpMethod.Put, "/api/v1/kerberos/accounts/etl", ServerRole.Admin, body);
        Assert.Equal((HttpStatusCode)422, status);
        Assert.Contains("is not right", (string)answer!["error"]!);

        var audit = h.Audit.Read(new AuditQuery(TargetKind: KerberosAccounts.TargetKind, Limit: 50));
        Assert.Contains(audit, e => e.Entry.Outcome == AuditEvent.Refused);
        Assert.Contains(audit, e => e.Entry.Verb == KerberosAccounts.SetVerb && e.Entry.Outcome == AuditEvent.Failed);
        var (_, list) = await h.GetAsync("/api/v1/kerberos/accounts", ServerRole.Admin);
        Assert.Empty(list!["accounts"]!.AsArray());
    }
}
