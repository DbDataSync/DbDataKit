using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;

namespace DbDataKit.OdbcProxy.Tests;

/// <summary>Each call a caller with a suite certificate makes for a source is recorded: the caller, the source, the call, the run it says it reads for and how it ended.</summary>
public sealed class AuditTests
{
    private sealed class Records : IOdbcProxyAudit
    {
        public List<OdbcProxyRead> All { get; } = [];

        public void Record(OdbcProxyRead read)
        {
            lock (All) All.Add(read);
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_read_a_refused_statement_and_an_unknown_source_are_recorded_with_the_caller_and_the_run_it_names()
    {
        var records = new Records();
        await using var rig = await ProxyRig.StartAsync(rows: 10, audit: records);
        await using (var sales = await rig.ConnectAsync("sales", onBehalfOf: "run:42\u0007"))
        {
            await using (var result = await sales.QueryAsync(new DatabaseCommand("SELECT id FROM orders"), cancellationToken: Token))
                await foreach (var _ in result.ReadBatchesAsync(Token)) { }
            await Assert.ThrowsAsync<ConnectionApiException>(() => sales.QueryAsync(new DatabaseCommand("DELETE FROM orders"), cancellationToken: Token));
        }
        await using (var nowhere = await rig.ConnectAsync("nowhere"))
            await Assert.ThrowsAsync<ConnectionApiException>(() => nowhere.QueryAsync(new DatabaseCommand("SELECT 1"), cancellationToken: Token));
        // a caller the policy does not let read the source is recorded with the refusal
        await using (var hr = await rig.ConnectAsync("hr", by: rig.Stranger))
            await Assert.ThrowsAsync<ConnectionApiException>(() => hr.QueryAsync(new DatabaseCommand("SELECT 1"), cancellationToken: Token));

        Assert.Equal(
            [("sales", OdbcProxyCalls.Query, "run:42", "ok"), ("sales", OdbcProxyCalls.Query, "run:42", "refused: not-a-select"), ("nowhere", OdbcProxyCalls.Query, null, "refused: unknown-source"),
                ("hr", OdbcProxyCalls.Query, null, "refused: not-allowed")],
            records.All.Select(r => (r.Caller.Source, r.Call, r.OnBehalfOf, r.Outcome)).ToList());
        Assert.Equal([ProxyRig.Group, ProxyRig.Group, ProxyRig.Group, ProxyRig.OtherGroup], records.All.Select(r => r.Caller.Group));
        Assert.All(records.All, r => Assert.Equal("runner", r.Caller.Kind));
        Assert.Equal($"spiffe://{DbDataKit.Trust.LocalSuiteIssuer.TestDomain}/runner/{ProxyRig.Group}/runner-1", records.All[0].Caller.Peer);
    }
}
