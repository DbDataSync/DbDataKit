using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Connections.Api.Files;
using DbDataKit.Connections.Api.Http;
using DbDataKit.Dialect;
using DbDataKit.Jobs;
using DbDataKit.Jobs.Testing;
using DbDataKit.Monitoring;
using Xunit;

namespace DbDataKit.Connectors.Hosted.Tests;

public sealed class CopySlots : Slots
{
    public Slot<IFilesConnection> Inbox { get; } = new("inbox", "sftp");

    public Slot<IDatabaseConnection> Warehouse { get; } = new("warehouse", EngineNames.DuckDb);

    public Slot<IHttpConnection> Supplier { get; } = new("supplier", "http");
}

/// <summary>A job written for hosted connections: it reads a file and an API page and writes a row count, reaching nothing but its slots.</summary>
[RunnerTask("copy"), HostedConnections]
public sealed class Copy : RunnerJob<NoInput, NoProgress, CopySlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        int lines;
        await using (var inbox = await Slots.Inbox.OpenAsync(ct))
        {
            await using var file = await inbox.OpenReadAsync("orders.csv", ct);
            using var reader = new StreamReader(file);
            lines = (await reader.ReadToEndAsync(ct)).Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
            await inbox.WriteAsync("done/count.txt", new MemoryStream(System.Text.Encoding.UTF8.GetBytes(lines.ToString(System.Globalization.CultureInfo.InvariantCulture))), ct);
        }

        string status;
        await using (var supplier = await Slots.Supplier.OpenAsync(ct))
            status = (await supplier.SendAsync(HttpApiRequest.Get("orders"), ct)).Text;

        await using var warehouse = await Slots.Warehouse.OpenAsync(ct);
        await warehouse.ExecuteAsync(new DatabaseCommand($"insert into counts values ({lines}, '{status}')"), ct);
    }
}

public sealed class TestConnectionsTests
{
    [Fact]
    public async Task A_hosted_job_runs_against_the_fakes_and_every_call_is_recorded()
    {
        var share = new FakeFileShare().Put("orders.csv", "a\nb\nc\n");
        await using var connections = new TestConnections("copy")
            .Files("inbox", share)
            .Database("warehouse")
            .Http("supplier", new HttpRecording().Add("GET", "https://api.test/orders", json: "\"open\""));
        await connections.ExecuteAsync("warehouse", "create table counts (n integer, status varchar)");

        using var sim = new RunSimulator<Copy>(slots: connections.Opener);
        await sim.RunAsync();

        Assert.Equal(RunOutcome.Succeeded, sim.Outcome);
        Assert.Equal("3", share.Text("done/count.txt"));
        await using (var db = await connections.DatabaseAsync("warehouse"))
        await using (var result = await db.QueryAsync(new DatabaseCommand("select n, status from counts")))
        {
            var rows = 0;
            await foreach (var batch in result.ReadBatchesAsync()) rows += batch.Length;
            Assert.Equal(1, rows);
        }

        var operations = connections.Calls.Select(c => $"{c.Binding.Slot} {c.Operation} {c.Outcome}").ToList();
        Assert.Contains("inbox files.write Succeeded", operations);
        Assert.Contains("supplier http.send Succeeded", operations);
        Assert.Contains("warehouse database.execute Succeeded", operations);
        Assert.All(connections.Calls, c => Assert.Null(c.Detail));
    }

    [Fact]
    public async Task The_job_the_runner_runs_in_its_executor_tests_runs_against_fakes_with_no_change_and_meets_the_same_refusals()
    {
        // DbDataKit.Runner.TestPackage.Hosted is the job HostedConnectionTests runs through the real executor and task host on a Runner
        var share = new FakeFileShare().Put("orders.csv", "id,amount\n1,10.50\n2,4.25\n");
        await using var connections = new TestConnections("hosted")
            .Files("inbox", share)
            .Database("warehouse", readOnly: true)
            .Http("supplier", new HttpRecording().Add("GET", "https://api.test/orders?page=1", json: """{"orders":[17,18]}"""));
        await connections.ExecuteAsync("warehouse", "create table orders(id integer, amount decimal(10,2)); insert into orders values (1, 10.50), (2, 4.25), (3, 7.00);");

        using var sim = new RunSimulator<DbDataKit.Runner.TestPackage.Hosted>(input: new DbDataKit.Runner.TestPackage.HostedInput(), slots: connections.Opener);
        await sim.RunAsync();

        Assert.Equal(RunOutcome.Succeeded, sim.Outcome);
        Assert.Equal("id,amount\n1,10.50\n2,4.25\n", share.Text("archive/orders.csv"));
        var calls = connections.Calls;
        Assert.Contains(calls, c => c is { Operation: "files.write", Outcome: HostedCallOutcome.Succeeded, Target: "archive/orders.csv" });
        Assert.Contains(calls, c => c is { Operation: "database.query", Outcome: HostedCallOutcome.Succeeded, Binding.Slot: "warehouse" });
        Assert.Contains(calls, c => c is { Operation: "http.send", Outcome: HostedCallOutcome.Succeeded, Status: 200 });
        // the refusals the Runner gives, from the same guards
        Assert.Contains(calls, c => c is { Operation: "database.execute", Outcome: HostedCallOutcome.Refused, FailureCode: "binding-read-only" });
        Assert.Contains(calls, c => c is { Operation: "database.query", Outcome: HostedCallOutcome.Refused, FailureCode: "binding-read-only" });
        Assert.Contains(calls, c => c is { Operation: "http.send", Outcome: HostedCallOutcome.Refused, FailureCode: "address-outside-connection" });
    }

    [Fact]
    public async Task A_read_only_binding_refuses_a_write_as_on_a_runner_and_the_refusal_is_recorded()
    {
        var folder = Directory.CreateTempSubdirectory("test-connections-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "orders.csv"), "a\n");
            await using var connections = new TestConnections().Files("inbox", folder, readOnly: true);
            var inbox = (IFilesConnection)await connections.Opener("inbox", typeof(IFilesConnection), CancellationToken.None);
            var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => inbox.WriteAsync("x.txt", new MemoryStream([1])));
            Assert.Equal("binding-read-only", refused.Failure.Code);
            Assert.Contains(connections.CallsOf("inbox"), c => c.Operation == "files.write" && c.Outcome == HostedCallOutcome.Refused);
            Assert.False(File.Exists(Path.Combine(folder, "x.txt")));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task A_slot_the_test_does_not_bind_fails_naming_the_ones_it_does()
    {
        await using var connections = new TestConnections().Database("warehouse");
        var unbound = await Assert.ThrowsAsync<ConnectionApiException>(() => connections.Opener("inbox", typeof(IFilesConnection), CancellationToken.None));
        Assert.Equal("slot-unbound", unbound.Failure.Code);
        Assert.Contains("warehouse", unbound.Message);
        var mismatch = await Assert.ThrowsAsync<ConnectionApiException>(() => connections.Opener("warehouse", typeof(IFilesConnection), CancellationToken.None));
        Assert.Equal("api-mismatch", mismatch.Failure.Code);
    }
}
