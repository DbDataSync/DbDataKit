using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Testing;
using DbDataKit.Web.Trust;

namespace DbDataGateway.Tests.Config;

/// <summary>The Gateway's Kerberos accounts through the management API: made from a password the fake KDC checks, kept in the Gateway's secrets and hidden from its secrets list, each call and keytab read on the audit.</summary>
public sealed partial class ManagementTests
{
    [Fact]
    public async Task An_administrator_makes_checks_and_deletes_a_Kerberos_account_and_each_step_is_audited()
    {
        await using var kdc = new FakeKdc("CORP.EXAMPLE", "svc-etl", "S3cret-pass!");
        await StartAsync();
        var server = await PairAsync();
        var body = $$"""{"account": "svc-etl", "domain": "corp.example", "password": "S3cret-pass!", "kdcs": ["{{kdc.Address}}"]}""";

        var refused = await CallAsync(server, HttpMethod.Put, "/api/v1/kerberos/accounts/etl", ServerRole.Viewer, body);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        var made = await CallAsync(server, HttpMethod.Put, "/api/v1/kerberos/accounts/etl", ServerRole.Admin, body);
        var madeText = await made.Content.ReadAsStringAsync();
        Assert.True(made.StatusCode == HttpStatusCode.OK, madeText);
        Assert.DoesNotContain("S3cret-pass!", madeText, StringComparison.Ordinal);
        Assert.Equal("svc-etl@CORP.EXAMPLE", (string)JsonNode.Parse(madeText)!["principal"]!);

        var list = JsonNode.Parse(await (await CallAsync(server, HttpMethod.Get, "/api/v1/kerberos/accounts", ServerRole.Admin)).Content.ReadAsStringAsync())!;
        Assert.Equal(["etl"], list["accounts"]!.AsArray().Select(a => (string)a!["name"]!));

        var check = await CallAsync(server, HttpMethod.Post, "/api/v1/kerberos/accounts/etl/check", ServerRole.Admin);
        Assert.Equal(HttpStatusCode.OK, check.StatusCode);

        // the keytab and the account are the Gateway's own secrets: the secrets list does not show them
        var secrets = await (await CallAsync(server, HttpMethod.Get, "/api/v1/secrets", ServerRole.Admin)).Content.ReadAsStringAsync();
        Assert.DoesNotContain("kerberos", secrets, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.OK, (await CallAsync(server, HttpMethod.Delete, "/api/v1/kerberos/accounts/etl", ServerRole.Admin)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CallAsync(server, HttpMethod.Get, "/api/v1/kerberos/accounts/etl", ServerRole.Admin)).StatusCode);

        var audit = DbDataKit.State.Api.StateAuditLog.Management(app.Services.GetRequiredService<DbDataKit.State.StateDatabase>(), DbDataGateway.Server.State.GatewayState.ServiceId).Read(50);
        Assert.Contains(audit, e => e.Command == "kerberos.account.put" && e.Outcome == "refused");
        Assert.Contains(audit, e => e.Command == "kerberos.account.set" && e.Outcome == "ok" && e.Target == "etl");
        Assert.Contains(audit, e => e.Command == "kerberos.keytab.read" && e.Target == "etl");
        Assert.Contains(audit, e => e.Command == "kerberos.account.delete" && e.Target == "etl");
    }
}
