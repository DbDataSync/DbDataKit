using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;

namespace DbDataKit.OdbcProxy.Tests;

/// <summary>Each call a caller with a good credential makes for a source is recorded: the group, the source, the call, the run it says it reads for and how it ended.</summary>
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
        await using (var sales = rig.Connect("sales", onBehalfOf: "run:42\u0007"))
        {
            await using (var result = await sales.QueryAsync(new DatabaseCommand("SELECT id FROM orders"), cancellationToken: Token))
                await foreach (var _ in result.ReadBatchesAsync(Token)) { }
            await Assert.ThrowsAsync<ConnectionApiException>(() => sales.QueryAsync(new DatabaseCommand("DELETE FROM orders"), cancellationToken: Token));
        }
        await using (var nowhere = rig.Connect("nowhere"))
            await Assert.ThrowsAsync<ConnectionApiException>(() => nowhere.QueryAsync(new DatabaseCommand("SELECT 1"), cancellationToken: Token));
        // a credential for another source is refused before the proxy knows who calls: the log has it, the audit does not
        await using (var hr = rig.Connect("hr", grant: rig.Grant("sales")))
            await Assert.ThrowsAsync<ConnectionApiException>(() => hr.QueryAsync(new DatabaseCommand("SELECT 1"), cancellationToken: Token));

        Assert.Equal(
            [("sales", OdbcProxyCalls.Query, "run:42", "ok"), ("sales", OdbcProxyCalls.Query, "run:42", "refused: not-a-select"), ("nowhere", OdbcProxyCalls.Query, null, "refused: unknown-source")],
            records.All.Select(r => (r.Caller.Source, r.Call, r.OnBehalfOf, r.Outcome)).ToList());
        Assert.All(records.All, r => Assert.Equal((ProxyRig.ConsoleId, ProxyRig.Group), (r.Caller.ConsoleId, r.Caller.Group)));
    }
}
