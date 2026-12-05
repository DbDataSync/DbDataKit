using System.Diagnostics;
using System.Text;
using DbDataKit.Monitoring;
using DbDataKit.Runner.Scheduler;
using DbDataKit.Scheduling;
using DbDataKit.State;
using static DbDataKit.Runner.Tests.SchedulerHarness;

namespace DbDataKit.Runner.Tests;

// MEASUREMENT ONLY: compares SQLite settings on the machine it runs on; removed before the branch is ready.
// It fails on purpose so the test loop keeps its whole output (the report) as an artifact.
public sealed class SqliteMeasureTests
{
    private static readonly StateDatabase.SqliteVariant[] Variants =
    [
        new("delete-full-nopool", false, "", false),
        new("delete-normal-nopool", false, "PRAGMA synchronous = NORMAL;", false),
        new("wal-full-nopool", false, "PRAGMA journal_mode = WAL;", false),
        new("wal-normal-nopool", false, "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;", false),
        new("delete-full-pool", true, "", false),
        new("wal-normal-pool", true, "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;", false),
        new("wal-normal-pool-once", true, "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;", true),
        new("delete-full-nopool-once", false, "", true),
        new("wal-normal-nopool-once", false, "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;", true),
    ];

    [Fact]
    public async Task Measure()
    {
        var report = new StringBuilder();
        report.AppendLine($"MEASURE os={System.Runtime.InteropServices.RuntimeInformation.OSDescription} cores={Environment.ProcessorCount}");
        try
        {
            for (var round = 1; round <= 2; round++)
            {
                foreach (var v in round == 1 ? Variants : Variants.Reverse())
                {
                    StateDatabase.SqliteMeasure = v;
                    try
                    {
                        report.AppendLine($"MEASURE round={round} variant={v.Name} {Single(v)} {await Contended()} {await Ticking()}");
                    }
                    catch (Exception ex)
                    {
                        report.AppendLine($"MEASURE round={round} variant={v.Name} broke: {ex.GetType().Name}: {ex.Message.Split('\n')[0]}");
                    }
                    finally
                    {
                        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                    }
                }
            }
        }
        finally
        {
            StateDatabase.SqliteMeasure = null;
        }

        Assert.Fail(report.ToString());
    }

    private static string P(List<double> ms)
    {
        if (ms.Count == 0) return "n=0";
        ms.Sort();
        double At(double q) => ms[Math.Min(ms.Count - 1, (int)Math.Floor(q * ms.Count))];
        return $"n={ms.Count},p50={At(0.5):F1},p95={At(0.95):F1},max={ms[^1]:F1}";
    }

    // one thread, no contention: a read store call and a write store call, each opening its own connection
    private static string Single(StateDatabase.SqliteVariant v)
    {
        using var h = new SchedulerHarness(StateEngineIds.Sqlite);
        var reads = new List<double>();
        var writes = new List<double>();
        for (var i = 0; i < 200; i++)
        {
            var sw = Stopwatch.StartNew();
            h.Queue.FindByRun(Guid.NewGuid());
            reads.Add(sw.Elapsed.TotalMilliseconds);
        }
        for (var i = 0; i < 100; i++)
        {
            var sw = Stopwatch.StartNew();
            var id = h.Runs.Start("pkg/prod/job");
            h.Runs.Finish(id, RunOutcome.Succeeded);
            writes.Add(sw.Elapsed.TotalMilliseconds);
        }
        return $"read[{P(reads)}] write2[{P(writes)}]";
    }

    // four writers and two readers on the same file at once, as a server's loops and its API calls are
    private static async Task<string> Contended()
    {
        using var h = new SchedulerHarness(StateEngineIds.Sqlite);
        var writes = new List<double>();
        var reads = new List<double>();
        var errors = 0;
        var total = Stopwatch.StartNew();
        var tasks = new List<Task>();
        for (var w = 0; w < 4; w++)
            tasks.Add(Task.Run(() =>
            {
                for (var i = 0; i < 40; i++)
                {
                    var sw = Stopwatch.StartNew();
                    try
                    {
                        var id = h.Runs.Start("pkg/prod/job");
                        h.Runs.Finish(id, RunOutcome.Succeeded);
                    }
                    catch (Exception) { Interlocked.Increment(ref errors); }
                    lock (writes) writes.Add(sw.Elapsed.TotalMilliseconds);
                }
            }));
        for (var r = 0; r < 2; r++)
            tasks.Add(Task.Run(() =>
            {
                for (var i = 0; i < 80; i++)
                {
                    var sw = Stopwatch.StartNew();
                    try { h.Runs.Read(new RunQuery(Limit: 20)); }
                    catch (Exception) { Interlocked.Increment(ref errors); }
                    lock (reads) reads.Add(sw.Elapsed.TotalMilliseconds);
                }
            }));
        await Task.WhenAll(tasks);
        return $"contended[total={total.Elapsed.TotalSeconds:F1}s,errors={errors}] cw[{P(writes)}] cr[{P(reads)}]";
    }

    // the scheduler test that failed on Windows: a thread ticks the loop while runs are queued one after another
    private static async Task<string> Ticking()
    {
        using var h = new SchedulerHarness(StateEngineIds.Sqlite);
        h.Versions.Add(Package, "3", Manifest(Package, Def("preflight", allowOverlap: true)));
        var runner = new FakeRunner(h.Database);
        var scheduler = h.NewScheduler(runner);
        var task = new TaskRef(Package, Channel, "preflight");
        using var stop = new CancellationTokenSource();
        var tickMs = new List<double>();
        var ticking = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var took = Stopwatch.StartNew();
                await scheduler.TickAsync();
                lock (tickMs) tickMs.Add(took.Elapsed.TotalMilliseconds);
                await Task.Delay(Math.Max(1, (int)took.ElapsedMilliseconds));
            }
        });
        var runMs = new List<double>();
        var total = Stopwatch.StartNew();
        try
        {
            for (var i = 0; i < 30 && total.Elapsed < TimeSpan.FromSeconds(90); i++)
            {
                var sw = Stopwatch.StartNew();
                var id = await scheduler.RunVersionAsync(task, "3", requestedBy: "Ada");
                while (!runner.Requests.Any(r => r.RunId == id) && sw.Elapsed < TimeSpan.FromSeconds(60)) await Task.Delay(5);
                await scheduler.WhenIdleAsync();
                runMs.Add(sw.Elapsed.TotalMilliseconds);
            }
        }
        finally
        {
            await stop.CancelAsync();
            await ticking;
            await scheduler.WhenIdleAsync();
        }
        List<double> ticks;
        lock (tickMs) ticks = [.. tickMs];
        return $"ticking[total={total.Elapsed.TotalSeconds:F1}s] run[{P(runMs)}] tick[{P(ticks)}]";
    }
}
