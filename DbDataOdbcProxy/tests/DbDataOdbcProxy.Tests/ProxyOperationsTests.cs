using System.Text.Json.Nodes;
using DbDataKit.Logs;
using DbDataKit.Operations;
using DbDataKit.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace DbDataOdbcProxy.Tests;

/// <summary>
/// The operations on the proxy's failures and log, run through a pipeline that records in the proxy's <c>audit.log</c>, as the proxy's management API runs them.
/// </summary>
public sealed class ProxyOperationsTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("proxy-operations-");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public async Task A_level_set_and_cleared_on_the_proxy_is_recorded_in_its_audit_as_the_persons_call()
    {
        using var book = LogBook.Open(Path.Combine(_folder.FullName, "logs"), new LogSettings(Level: LogLevel.Information));
        var audit = new ProxyAudit(_folder.FullName);
        var operations = new FailureOperations(book);
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Audit = audit.Operations(new HttpContextAccessor()) });
        var omar = new OperationCaller("omar", new HashSet<string> { "admin" }, OperationConnection.Web);

        var set = await pipeline.InvokeAsync(operations.LogLevelSet, omar, JsonNode.Parse("""{"level":"debug","for":"10m","category":"DbDataKit.OdbcProxy"}"""), cancellation: Ct);
        Assert.True(set.Ok, set.Error?.Message);
        Assert.Equal(LogLevel.Debug, book.Levels.LowestFor("DbDataKit.OdbcProxy.Flight"));
        var cleared = await pipeline.InvokeAsync(operations.LogLevelClear, omar, JsonNode.Parse("""{"category":"DbDataKit.OdbcProxy"}"""), cancellation: Ct);
        Assert.True(cleared.Ok, cleared.Error?.Message);

        var entries = audit.Log.Read();
        Assert.Equal([("log-level.set", "DbDataKit.OdbcProxy", "omar", "ok"), ("log-level.clear", "DbDataKit.OdbcProxy", "omar", "ok")],
            entries.Select(e => (e.Command, e.Target, e.UserId, e.Outcome)));
        Assert.Contains("debug", entries[0].Detail, StringComparison.Ordinal);
        Assert.Contains("10m", entries[0].Detail, StringComparison.Ordinal);
    }
}
