using DbDataKit.Testing;
using System.Text.Json.Nodes;

namespace DbDataKit.Kerberos.Tests;

public class KerberosAccountsApiTests
{
    private static readonly KerberosActor Ana = new("person", "ana");

    [Fact]
    public async Task Each_call_answers_with_its_status_and_a_kdcs_refusal_is_422_in_its_words()
    {
        await using var kdc = new FakeKdc("EXAMPLE.COM", "svc-etl", "Pw-1");
        var store = new MemorySecrets();
        var api = new KerberosAccountsApi(new KerberosAccounts("gateway", store, store));
        var audit = new List<KerberosAuditEntry>();
        Task<KerberosApiResult> Call(string method, string[] rest, string? body = null) => api.HandleAsync(method, rest, body, Ana, audit.Add, CancellationToken.None);
        string Body(string password) => new JsonObject { ["account"] = "svc-etl", ["domain"] = "Example.com", ["password"] = password, ["kdcs"] = new JsonArray(kdc.Address) }.ToJsonString();

        Assert.Equal(400, (await Call("PUT", ["etl"], "{\"account\": \"svc-etl\"}")).Status);
        Assert.Equal(400, (await Call("PUT", ["etl"], "not json")).Status);
        var refused = await Call("PUT", ["etl"], Body("wrong"));
        Assert.Equal(422, refused.Status);
        Assert.Contains("is not right", (string)refused.Body["error"]!);

        var made = await Call("PUT", ["ETL"], Body("Pw-1"));
        Assert.Equal(200, made.Status);
        Assert.Equal("etl", (string)made.Body["name"]!);
        Assert.Equal("example.com", (string)made.Body["domain"]!);
        Assert.Equal("kerberos-account/1", (string)made.Body["format"]!);
        Assert.Contains("dbdatakit:gateway:kerberos:etl:keytab", store.Values.Keys);

        Assert.Single((JsonArray)(await Call("GET", [])).Body["accounts"]!);
        Assert.Equal(200, (await Call("GET", ["etl"])).Status);
        Assert.True((bool)(await Call("POST", ["etl", "check"])).Body["ok"]!);
        Assert.Equal(404, (await Call("POST", ["nobody", "check"])).Status);
        Assert.Equal(200, (await Call("DELETE", ["etl"])).Status);
        Assert.Equal(404, (await Call("GET", ["etl"])).Status);
        Assert.Equal(404, (await Call("DELETE", ["etl"])).Status);
        Assert.Equal(404, (await Call("PATCH", ["etl"])).Status);
    }
}
