using System.Net;
using System.Net.Sockets;
using DbDataKit.Monitoring;
using DbDataKit.State;
using DbDataKit.State.Engines.Housekeeping;
using DbDataKit.State.Engines.Snapshots;
using DbDataKit.Testing.State;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Server.State;
using Microsoft.AspNetCore.Builder;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataGateway.Tests.Config;

/// <summary>Plan 35 I1: the Gateway keeps its own state in its own process: retention and a snapshot on the interval of the <c>housekeeping:</c> part of its <c>state:</c> section in <c>server.yaml</c>, each run recorded in its state.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class GatewayHousekeepingTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dbgateway-housekeeping-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<TestStateDatabase> _databases = [];

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        foreach (var database in _databases) database.Dispose();
        TestFolder.Delete(_root);
        return ValueTask.CompletedTask;
    }

    public static TheoryData<string> Engines => [EngineNames.Postgres, EngineNames.SqlServer];

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task The_gateway_runs_retention_and_a_snapshot_of_its_state_on_its_interval_and_records_each_run(string engine)
    {
        string[] state = Scratch(engine);
        Directory.CreateDirectory(GatewayConfigFile.DirectoryIn(_root));
        File.WriteAllText(Path.Combine(GatewayConfigFile.DirectoryIn(_root), "server.yaml"),
            "schemaVersion: 2\ntls: { mode: selfSigned }\nstate:\n  housekeeping:\n    retention_every_minutes: 0.02\n    backup_directory: backups\n    backup_every_hours: 0.0003\n    backup_keep: 2\n");
        var app = TestGateway.Build([$"--Gateway:DataDirectory={_root}", "--Gateway:FlightSql:Listen=https://127.0.0.1:0", "--Gateway:Management:Enabled=false", .. state]);
        await app.StartAsync();
        try
        {
            var runs = new RunStore(app.Services.GetRequiredService<StateDatabase>(), GatewayState.ServiceId);
            int Succeeded(string job) => runs.Read(new RunQuery(GatewayState.ServiceId, job, RunOutcome.Succeeded)).Count;
            var until = DateTime.UtcNow.AddSeconds(60);
            while (DateTime.UtcNow < until && (Succeeded(StateHousekeeping.RetentionJobId) < 2 || Succeeded(StateHousekeeping.BackupJobId) < 2)) await Task.Delay(200);

            Assert.True(Succeeded(StateHousekeeping.RetentionJobId) >= 2, "retention ran twice and was recorded");
            Assert.True(Succeeded(StateHousekeeping.BackupJobId) >= 2, "the snapshot ran twice and was recorded");
            var kept = StateBackupJob.List(Path.Combine(_root, "backups"));
            Assert.InRange(kept.Count, 1, 2);
            Assert.All(kept, k => Assert.True(File.Exists(Path.Combine(k, "manifest.json"))));
        }
        finally
        {
            try { await app.StopAsync(); } catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException) { }
            await app.DisposeAsync();
        }
    }

    [Fact]
    public void A_housekeeping_setting_that_is_not_one_is_refused_naming_it()
    {
        var options = new GatewayStateOptions { Housekeeping = { ["backup_kept"] = "3" } };
        var refused = Assert.Throws<InvalidOperationException>(() => options.ToSettings());
        Assert.Contains("state.housekeeping.backup_kept", refused.Message, StringComparison.Ordinal);
    }

    private string[] Scratch(string engine)
    {
        var database = TestStateDatabase.Create(engine);
        _databases.Add(database);
        return [$"--Gateway:State:Engine={database.Engine}", $"--Gateway:State:Connection={database.Connection}"];
    }
}
