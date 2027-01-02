using System.Diagnostics;
using DbDataKit.Jobs;
using DbDataKit.Jobs.Api;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Runner.TestPackage;

// Jobs whose behaviour the executor has to get right. Each writes the lines the tests wait for to standard output.

/// <summary>Succeeds, with a count.</summary>
[RunnerTask("ok")]
public sealed class Ok : RunnerJob<NoInput, NoProgress, NoSlots>
{
    private static readonly Counter Done = new("done");

    protected override Task RunAsync(CancellationToken ct)
    {
        Console.WriteLine("hello from ok");
        Console.Error.WriteLine("a warning on standard error");
        Count(Done, 5);
        return Task.CompletedTask;
    }
}

/// <summary>Reports what it read and wrote with the DbDataKit.Jobs library's run.Lineage: an outside system each way, a table of its own naming and a dataset identity (plan 27a IX12, plan 24a UC13).</summary>
[RunnerTask("reports")]
public sealed class Reports : RunnerJob<NoInput, NoProgress, NoSlots>
{
    protected override Task RunAsync(CancellationToken ct)
    {
        Run.Lineage(["external://http-api/crm", "crm.orders"], ["sqlserver://wh/Sales.dbo.orders", "external://sftp/exports", "orders_staging"]);
        Console.WriteLine("reported");
        return Task.CompletedTask;
    }
}

public sealed class TallyProgress : Progress
{
    [Checkpoint]
    public long Seen { get; set; }
}

/// <summary>Counts its own runs in a checkpoint: prints what it saw, then moves it by one. Staging tests read the checkpoint to see what a migration did to it.</summary>
[RunnerTask("tally")]
public sealed class Tally : RunnerJob<NoInput, TallyProgress, NoSlots>
{
    protected override Task RunAsync(CancellationToken ct)
    {
        Console.WriteLine($"tally saw {Progress.Seen}");
        Progress.Seen += 1;
        return Task.CompletedTask;
    }
}

public sealed record LingersInput(string? ReleaseFile = null);

/// <summary>
/// A run in flight while a version is activated. With <c>release_file</c> it ends when that file exists (the test says when, so it never ends before the test has seen what it waits for; a stalled CI runner
/// made a fixed time too short), at the latest after five minutes; without it, after twelve seconds.
/// </summary>
[RunnerTask("lingers")]
public sealed class Lingers : RunnerJob<LingersInput, NoProgress, NoSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        Console.WriteLine("lingering");
        if (Input.ReleaseFile is not { Length: > 0 } release)
        {
            // on purpose: fake work that takes time, for a caller that gives no release file
            await Task.Delay(TimeSpan.FromSeconds(12), ct);
            return;
        }

        var until = DateTime.UtcNow.AddMinutes(5);
        while (!File.Exists(release) && DateTime.UtcNow < until) await Task.Delay(50, ct);
    }
}

/// <summary>Throws: DbDataKit.Jobs classifies it as a permanent failure and sends the end message.</summary>
[RunnerTask("fails")]
public sealed class Fails : RunnerJob<NoInput, NoProgress, NoSlots>
{
    protected override Task RunAsync(CancellationToken ct) => throw new InvalidOperationException("the job broke");
}

public sealed record MisspelledInput(string Engine = "", string Connection = "");

/// <summary>Reads a column whose name is misspelled (<c>regoin</c>) on the test database it is given, and lets the database's failure out of its body.</summary>
[RunnerTask("reads-misspelled")]
public sealed class ReadsMisspelled : RunnerJob<MisspelledInput, NoProgress, NoSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        await using System.Data.Common.DbConnection connection = Input.Engine == "mssql"
            ? new Microsoft.Data.SqlClient.SqlConnection(Input.Connection)
            : new Npgsql.NpgsqlConnection(Input.Connection);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT regoin FROM (SELECT 1 AS region) orders";
        await command.ExecuteScalarAsync(ct);
    }
}

/// <summary>Prints that it is ready and waits for the stop request; stops promptly when it comes.</summary>
[RunnerTask("waits")]
public sealed class Waits : RunnerJob<NoInput, NoProgress, NoSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        Console.WriteLine("ready");
        try
        {
            await Task.Delay(Timeout.Infinite, ct);
        }
        finally
        {
            Console.WriteLine("stopping on request");
        }
    }
}

/// <summary>Ignores the stop request and the time: blocks a thread.</summary>
[RunnerTask("stubborn")]
public sealed class Stubborn : RunnerJob<NoInput, NoProgress, NoSlots>
{
    protected override Task RunAsync(CancellationToken ct)
    {
        Console.WriteLine("ready");
        // a foreground thread: the process does not exit until it is killed, even after the task host sent the end message
        var done = new TaskCompletionSource();
        new Thread(() =>
        {
            // on purpose: fake work that outlives the run, until the process is killed
            Thread.Sleep(TimeSpan.FromMinutes(2));
            done.SetResult();
        })
        { IsBackground = false }.Start();
        return done.Task;
    }
}

/// <summary>Exits the process with code 0 in the middle of the job: no end message.</summary>
[RunnerTask("exits-zero")]
public sealed class ExitsZero : RunnerJob<NoInput, NoProgress, NoSlots>
{
    protected override Task RunAsync(CancellationToken ct)
    {
        Console.WriteLine("about to exit silently");
        Environment.Exit(0);
        return Task.CompletedTask;
    }
}

/// <summary>Exits the process with code 3 in the middle of the job: no end message.</summary>
[RunnerTask("exits-three")]
public sealed class ExitsThree : RunnerJob<NoInput, NoProgress, NoSlots>
{
    protected override Task RunAsync(CancellationToken ct)
    {
        Environment.Exit(3);
        return Task.CompletedTask;
    }
}

/// <summary>Succeeds, and then kills its own process (SIGKILL) once the task host has sent the end message and is exiting.</summary>
[RunnerTask("crashes-after-end")]
public sealed class CrashesAfterEnd : RunnerJob<NoInput, NoProgress, NoSlots>
{
    protected override Task RunAsync(CancellationToken ct)
    {
        // The task host's Main returns only after the runner has acknowledged the end message, and the process is then exiting: it kills itself
        // there, so the crash always comes after the end however slow the machine is (a kill after a fixed wait came first on a loaded runner).
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Process.GetCurrentProcess().Kill();
        Console.WriteLine("done; crashing on exit");
        return Task.CompletedTask;
    }
}

public sealed record AllocationInput(int Megabytes = 1500);

/// <summary>Allocates and touches memory in steps until it is killed.</summary>
[RunnerTask("allocates")]
public sealed class Allocates : RunnerJob<AllocationInput, NoProgress, NoSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        var held = new List<byte[]>();
        for (var mb = 0; mb < Input.Megabytes; mb += 25)
        {
            var block = new byte[25 * 1024 * 1024];
            Array.Fill(block, (byte)1);
            held.Add(block);
            await Task.Delay(30, CancellationToken.None);
        }

        Console.WriteLine($"allocated {held.Count * 25} MB without being stopped");
    }
}

public sealed record SecretInput(string Secret);

/// <summary>Prints the secret it was given (as itself, inside JSON, and as part of a connection string) on both output streams.</summary>
[RunnerTask("prints-secret")]
public sealed class PrintsSecret : RunnerJob<SecretInput, NoProgress, NoSlots>
{
    protected override Task RunAsync(CancellationToken ct)
    {
        Console.WriteLine($"the password is {Input.Secret}");
        Console.Error.WriteLine($"{{\"token\":\"{Input.Secret}\"}}");
        Console.WriteLine($"Server=db;User Id=sa;Password={Input.Secret};");
        Console.WriteLine("and a harmless line");
        return Task.CompletedTask;
    }
}

/// <summary>Prints what the process can see of its surroundings, and writes a file to its scratch directory.</summary>
[RunnerTask("probe")]
public sealed class Probe : RunnerJob<NoInput, NoProgress, NoSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        var scratch = Environment.GetEnvironmentVariable("DBDATAKIT_SCRATCH_DIR");
        Console.WriteLine($"CWD={Directory.GetCurrentDirectory()}");
        Console.WriteLine($"SCRATCH={scratch}");
        Console.WriteLine($"TMP={Path.GetTempPath()}");
        Console.WriteLine($"PACKAGE={Environment.GetEnvironmentVariable("DBDATAKIT_PACKAGE_DIR")}");
        Console.WriteLine($"STATE_VAR={Environment.GetEnvironmentVariable("RUNNER_STATE_PASSWORD") ?? "unset"}");
        await File.WriteAllTextAsync(Path.Combine(scratch!, "work.txt"), "scratch content", ct);
        await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(), "temp.txt"), "temp content", ct);
        Console.WriteLine("ready");
        try
        {
            await Task.Delay(Timeout.Infinite, ct);
        }
        catch (OperationCanceledException)
        {
        }
    }
}

/// <summary>Writes a lot into its scratch directory.</summary>
[RunnerTask("fills-scratch")]
public sealed class FillsScratch : RunnerJob<NoInput, NoProgress, NoSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        var scratch = Environment.GetEnvironmentVariable("DBDATAKIT_SCRATCH_DIR")!;
        await File.WriteAllBytesAsync(Path.Combine(scratch, "big.bin"), new byte[3 * 1024 * 1024], ct);
        var locked = Path.Combine(scratch, "locked");
        Directory.CreateDirectory(locked);
        await File.WriteAllTextAsync(Path.Combine(locked, "readonly.txt"), "x", ct);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Path.Combine(locked, "readonly.txt"), UnixFileMode.UserRead);
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }
    }
}

/// <summary>Writes a lot into its scratch directory and then waits to be stopped (the runner stops it when the directory passes its limit).</summary>
[RunnerTask("fills-scratch-and-waits")]
public sealed class FillsScratchAndWaits : RunnerJob<NoInput, NoProgress, NoSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        var scratch = Environment.GetEnvironmentVariable("DBDATAKIT_SCRATCH_DIR")!;
        await File.WriteAllBytesAsync(Path.Combine(scratch, "big.bin"), new byte[3 * 1024 * 1024], ct);
        Console.WriteLine("filled");
        await Task.Delay(Timeout.Infinite, ct);
    }
}

/// <summary>Writes into its scratch directory and then exits without an end message.</summary>
[RunnerTask("fills-and-exits")]
public sealed class FillsAndExits : RunnerJob<NoInput, NoProgress, NoSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        var scratch = Environment.GetEnvironmentVariable("DBDATAKIT_SCRATCH_DIR")!;
        await File.WriteAllBytesAsync(Path.Combine(scratch, "big.bin"), new byte[3 * 1024 * 1024], ct);
        Environment.Exit(5);
    }
}

/// <summary>Tries to write into the package's directory, as a job that misbehaves would; succeeds only when every attempt was refused.</summary>
[RunnerTask("writes-package")]
public sealed class WritesPackage : RunnerJob<NoInput, NoProgress, NoSlots>
{
    protected override Task RunAsync(CancellationToken ct)
    {
        var package = Environment.GetEnvironmentVariable("DBDATAKIT_PACKAGE_DIR")!;
        var existing = Directory.EnumerateFiles(package, "*.dll").First();
        var attempts = new (string What, Action Try)[]
        {
            ("create a file", () => File.WriteAllText(Path.Combine(package, "intruder.txt"), "x")),
            ("overwrite a file", () => File.WriteAllText(existing, "x")),
            ("delete a file", () => File.Delete(existing)),
        };
        var allowed = new List<string>();
        foreach (var (what, attempt) in attempts)
        {
            try
            {
                attempt();
                allowed.Add(what);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                Console.WriteLine($"refused: {what} ({ex.GetType().Name})");
            }
        }

        if (allowed.Count > 0) throw new InvalidOperationException("the package directory allowed: " + string.Join(", ", allowed));
        return Task.CompletedTask;
    }
}

public sealed record ChargeInput(bool Block = false);

public static class ChargeSteps
{
    public static readonly ValueStep<string, string> Charge = Step.Value<string, string>("charge", id => id);
}

/// <summary>One step with a check: attempt 1 blocks inside the step (to be killed), attempt 2 recovers.</summary>
[RunnerTask("charge")]
public sealed class Charge : RunnerJob<ChargeInput, NoProgress, NoSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        var receipt = await Step(ChargeSteps.Charge, "order-1")
            .Check(ct =>
            {
                Console.WriteLine("recovery-check-ran");
                return Task.FromResult<string?>(null);
            })
            .RunAsync(async ct =>
            {
                Console.WriteLine("in-step");
                if (Input.Block) await Task.Delay(Timeout.Infinite, CancellationToken.None);
                Console.WriteLine("body-ran");
                return "charged";
            }, ct);
        Console.WriteLine($"receipt {receipt}");
    }
}

/// <summary>The slots of <see cref="Hosted"/>: each typed as a connection API, so each opens as a hosted connection the runner serves.</summary>
public sealed class HostedSlots : Slots
{
    public Slot<DbDataKit.Connections.Api.Files.IFilesConnection> Inbox { get; } = new("inbox", "sftp");

    public Slot<DbDataKit.Connections.Api.Database.IDatabaseConnection> Warehouse { get; } = new("warehouse", EngineNames.DuckDb);

    public Slot<DbDataKit.Connections.Api.Http.IHttpConnection> Supplier { get; } = new("supplier", "http");

    /// <summary>Bound to an HTTP connection whose host is not on the runner's outbound list.</summary>
    public Slot<DbDataKit.Connections.Api.Http.IHttpConnection> Elsewhere { get; } = new("elsewhere", "http");

    /// <summary>Bound to a database whose secret connection string names another host than the one stored with it.</summary>
    public Slot<DbDataKit.Connections.Api.Database.IDatabaseConnection> Moved { get; } = new("moved", EngineNames.Postgres);
}

public sealed record HostedInput(string? ReleaseFile = null);

/// <summary>
/// Reaches a file, a table and an API only through hosted connections, and tries what the runner refuses: a write on a read-only binding, an address outside the binding, a host off the outbound list and a connection whose secret
/// goes elsewhere. Prints one line per outcome, then waits for the release file so the test can read its environment.
/// </summary>
[RunnerTask("hosted")]
public sealed class Hosted : RunnerJob<HostedInput, NoProgress, HostedSlots>
{
    private static string Refusal(DbDataKit.Connections.Api.ConnectionApiException e) => $"{e.Failure.Kind} {e.Failure.Code}";

    protected override async Task RunAsync(CancellationToken ct)
    {
        await using (var inbox = await Slots.Inbox.OpenAsync(ct))
        {
            var names = (await inbox.ListAsync("/", cancellationToken: ct)).Select(i => i.Name);
            Console.WriteLine("files: " + string.Join(",", names));
            await using (var file = await inbox.OpenReadAsync("orders.csv", ct))
            using (var reader = new StreamReader(file))
                Console.WriteLine("file line: " + await reader.ReadLineAsync(ct));
            // handed on unread: the runner copies it, and its bytes never enter this process
            await inbox.WriteAsync("archive/orders.csv", await inbox.OpenReadAsync("orders.csv", ct), ct);
            Console.WriteLine("copied");
        }

        await using (var warehouse = await Slots.Warehouse.OpenAsync(ct))
        {
            await using var result = await warehouse.QueryAsync(new("select count(*) as n, sum(amount) as total from orders where amount > $min", new Dictionary<string, object?> { ["min"] = 0 }), cancellationToken: ct);
            await foreach (var batch in result.ReadBatchesAsync(ct))
                Console.WriteLine($"rows: n={((Apache.Arrow.Int64Array)batch.Column(0)).GetValue(0)}");
            try
            {
                await warehouse.ExecuteAsync(new("delete from orders"), ct);
                Console.WriteLine("statement ran");
            }
            catch (DbDataKit.Connections.Api.ConnectionApiException e) { Console.WriteLine("statement refused: " + Refusal(e)); }

            try
            {
                await using var deleting = await warehouse.QueryAsync(new("delete from orders returning id"), cancellationToken: ct);
                Console.WriteLine("query ran");
            }
            catch (DbDataKit.Connections.Api.ConnectionApiException e) { Console.WriteLine("query refused: " + Refusal(e)); }
        }

        await using (var supplier = await Slots.Supplier.OpenAsync(ct))
        {
            var response = await supplier.SendAsync(DbDataKit.Connections.Api.Http.HttpApiRequest.Get("orders", new KeyValuePair<string, string?>("page", "1")), ct);
            Console.WriteLine($"api: {response.Status} {response.Text}");
            try
            {
                await supplier.SendAsync(DbDataKit.Connections.Api.Http.HttpApiRequest.Get("https://other.example/orders"), ct);
                Console.WriteLine("other address sent");
            }
            catch (DbDataKit.Connections.Api.ConnectionApiException e) { Console.WriteLine("other address refused: " + Refusal(e)); }
        }

        try
        {
            await using var elsewhere = await Slots.Elsewhere.OpenAsync(ct);
            Console.WriteLine("elsewhere opened");
        }
        catch (DbDataKit.Connections.Api.ConnectionApiException e) { Console.WriteLine("elsewhere refused: " + Refusal(e)); }

        try
        {
            await using var moved = await Slots.Moved.OpenAsync(ct);
            Console.WriteLine("moved opened");
        }
        catch (DbDataKit.Connections.Api.ConnectionApiException e) { Console.WriteLine("moved refused: " + Refusal(e)); }

        Console.WriteLine("ready");
        if (Input.ReleaseFile is not { Length: > 0 } release) return;
        var until = DateTime.UtcNow.AddMinutes(5);
        while (!File.Exists(release) && DateTime.UtcNow < until) await Task.Delay(50, ct);
    }
}

/// <summary>The slots of <see cref="SandboxProbe"/>: a hosted files connection, and a slot of the older kind that asks the runner for its login.</summary>
public sealed class SandboxProbeSlots : Slots
{
    public Slot<DbDataKit.Connections.Api.Files.IFilesConnection> Inbox { get; } = new("inbox", "sftp");

    public Slot<object> Direct { get; } = new("direct", EngineNames.Postgres);
}

public sealed record SandboxProbeInput(string? HostFile = null, string? Address = null);

/// <summary>
/// A task written for hosted connections that tries what a sandbox keeps from it: it prints its account, the names of its variables, whether it can read a file of the host and connect to an address, then lists its hosted
/// slot and asks the runner for the login of its other slot. One line per outcome.
/// </summary>
[RunnerTask("sandbox-probe"), HostedConnections]
public sealed class SandboxProbe : RunnerJob<SandboxProbeInput, NoProgress, SandboxProbeSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        var uid = File.Exists("/proc/self/status") ? File.ReadLines("/proc/self/status").FirstOrDefault(l => l.StartsWith("Uid:", StringComparison.Ordinal))?.Split('\t', StringSplitOptions.RemoveEmptyEntries)[1] : "?";
        Console.WriteLine($"uid: {uid}");
        Console.WriteLine("variables: " + string.Join(",", Environment.GetEnvironmentVariables().Keys.Cast<string>().Order(StringComparer.Ordinal)));
        Console.WriteLine($"cwd: {Directory.GetCurrentDirectory()}");
        var kerberos = new List<string>();
        foreach (var folder in new[] { "/tmp", "/work", "/input", "/etc", "/var", "/root", "/home" }.Where(Directory.Exists))
            kerberos.AddRange(Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                .Where(f => Path.GetFileName(f) is var name && (name.EndsWith(".keytab", StringComparison.Ordinal) || name.StartsWith("krb5cc", StringComparison.Ordinal))));
        Console.WriteLine("kerberos files: " + (kerberos.Count == 0 ? "none" : string.Join(",", kerberos)));
        if (Input.HostFile is { Length: > 0 } hostFile)
        {
            try
            {
                Console.WriteLine("host file: read " + File.ReadAllText(hostFile).Length + " characters");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine("host file: " + e.GetType().Name);
            }
        }

        foreach (var address in new[] { Input.Address, "1.1.1.1:80" }.OfType<string>())
        {
            var parts = address.Split(':');
            using var client = new System.Net.Sockets.TcpClient();
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await client.ConnectAsync(parts[0], int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture), timeout.Token);
                Console.WriteLine($"connect {address}: connected");
            }
            catch (Exception e) when (e is System.Net.Sockets.SocketException or OperationCanceledException)
            {
                Console.WriteLine($"connect {address}: failed {(e as System.Net.Sockets.SocketException)?.SocketErrorCode.ToString() ?? "timeout"}");
            }
        }

        await using (var inbox = await Slots.Inbox.OpenAsync(ct))
            Console.WriteLine("files: " + string.Join(",", (await inbox.ListAsync("/", cancellationToken: ct)).Select(i => i.Name)));

        try
        {
            await Slots.Direct.OpenAsync(ct);
            Console.WriteLine("direct: opened");
        }
        catch (Exception e) when (e is RunnerProtocolException or InvalidOperationException)
        {
            Console.WriteLine($"direct: refused ({e.GetType().Name}) {e.Message}");
        }
    }
}

/// <summary>
/// A task written for hosted connections that succeeds only inside the sandbox: it fails unless it runs as the account 65534 and a connection to an outside
/// address fails, so a run that succeeded shows that the Runner ran it in a container of the sandbox. A check of a whole machine runs it, where the run's
/// output is not at hand but its outcome is.
/// </summary>
[RunnerTask("sandboxed"), HostedConnections]
public sealed class Sandboxed : RunnerJob<NoInput, NoProgress, NoSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        var uid = File.ReadLines("/proc/self/status").First(l => l.StartsWith("Uid:", StringComparison.Ordinal)).Split('\t', StringSplitOptions.RemoveEmptyEntries)[1];
        Console.WriteLine($"uid: {uid}");
        if (uid != "65534") throw new InvalidOperationException($"The task runs as the account {uid}, not as 65534: it is not in the sandbox.");
        using var client = new System.Net.Sockets.TcpClient();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await client.ConnectAsync("1.1.1.1", 80, timeout.Token);
        }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or OperationCanceledException)
        {
            Console.WriteLine($"connect 1.1.1.1:80: failed {(e as System.Net.Sockets.SocketException)?.SocketErrorCode.ToString() ?? "timeout"}");
            return;
        }
        throw new InvalidOperationException("The task reached 1.1.1.1:80: it has a network, so it is not in the sandbox.");
    }
}

/// <summary>
/// A task written for hosted connections that prints that it is ready and then ignores the stop request: a cancel ends it only when the Runner ends
/// its process after the grace period. A check of a whole machine cancels it to see that the Runner can end a task's process there.
/// </summary>
[RunnerTask("holds"), HostedConnections]
public sealed class Holds : RunnerJob<NoInput, NoProgress, NoSlots>
{
    protected override Task RunAsync(CancellationToken ct)
    {
        Console.WriteLine("ready");
        // on purpose: fake work that ignores the stop request, until the process is ended
        Thread.Sleep(TimeSpan.FromMinutes(10));
        return Task.CompletedTask;
    }
}

/// <summary>The slots of <see cref="GrantsHttp"/>: two API slots of the older kind, each asked for its grant.</summary>
public sealed class GrantsHttpSlots : Slots
{
    public Slot<ConnectionGrant> Web { get; } = new("web", "http");

    public Slot<ConnectionGrant> Listed { get; } = new("listed", "http");
}

/// <summary>An unsandboxed task that asks the runner for the grants of its two API slots, the first twice, and prints the connection of each.</summary>
[RunnerTask("grants-http")]
public sealed class GrantsHttp : RunnerJob<NoInput, NoProgress, GrantsHttpSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        Console.WriteLine("web: " + (await Slots.Web.OpenAsync(ct)).Connection);
        Console.WriteLine("web again: " + (await Slots.Web.OpenAsync(ct)).Connection);
        Console.WriteLine("listed: " + (await Slots.Listed.OpenAsync(ct)).Connection);
    }
}

/// <summary>The package's preflight: it finds one error, so an activation in a production channel that runs it waits for the person's confirmation.</summary>
[RunnerTask(DbDataKit.Runner.Preflight.TaskName)]
public sealed class FindsAnError : RunnerJob<NoInput, NoProgress, NoSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        var found = DbDataKit.Runner.Preflight.Document("orders", [new DbDataKit.Runner.PreflightFinding(DbDataKit.Runner.Preflight.Error, "The table orders is missing.", "orders")]);
        await Step(PreflightSteps.Findings, found).Repeatable().RunAsync(_ => Task.FromResult(found), ct);
    }
}

/// <summary>The step the test package's preflight records its findings under.</summary>
public static class PreflightSteps
{
    public static readonly ValueStep<System.Text.Json.Nodes.JsonObject, System.Text.Json.Nodes.JsonObject> Findings =
        Step.Value<System.Text.Json.Nodes.JsonObject, System.Text.Json.Nodes.JsonObject>(DbDataKit.Runner.Preflight.StepName, r => (string?)r["part"] ?? "preflight");
}

public sealed record AgentInput(string? Agent = null, string? Task = null);

/// <summary>
/// Runs the agent its input names on the task its input gives, with one tool of its own (<c>order_show</c>, which answers a fixed order), and prints the answer, how it stopped, the model that answered and the tools it called.
/// A refusal of the runner (an agent the run was not given) is printed with its message.
/// </summary>
[RunnerTask("agent")]
public sealed class AgentStep : RunnerJob<AgentInput, NoProgress, NoSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        Console.WriteLine("given: " + string.Join(",", Agents.Given.OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key}@{g.Value}")));
        var orderShow = new DbDataKit.Agents.AgentTool("order_show", "Show an order by its id.", DbDataKit.Cli.Traits.ReadsData,
            new System.Text.Json.Nodes.JsonObject { ["type"] = "object", ["properties"] = new System.Text.Json.Nodes.JsonObject { ["id"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string" } } }, "test package",
            (arguments, _) => Task.FromResult(new DbDataKit.Agents.ToolOutcome($"order {(string?)arguments["id"]}: shipped late", false)));
        DbDataKit.Agents.Runner.RunnerAgent agent;
        try { agent = await DbDataKit.Agents.Runner.RunnerAgent.LoadAsync(Agents, Input.Agent ?? "", ct); }
        catch (RunDefinitionException e)
        {
            Console.WriteLine("refused: " + e.Message);
            return;
        }

        var answer = await agent.RunAsync(Input.Task ?? "", [orderShow], ct);
        Console.WriteLine($"agent {agent.Name}@{agent.Version} stop: {answer.Stop}");
        Console.WriteLine("agent answer: " + answer.Text);
        Console.WriteLine("agent model: " + answer.Model);
        Console.WriteLine("agent calls: " + string.Join(",", answer.Calls.Select(c => $"{c.Tool}={c.Result}")));
    }
}

/// <summary>Runs the evaluation set of the agent its input names, as the Runner's built-in package does, and prints the score.</summary>
[RunnerTask("evaluate")]
public sealed class EvaluateAgent : RunnerJob<AgentInput, NoProgress, NoSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        var result = await DbDataKit.Agents.Runner.RunnerEvaluation.RunAsync(Agents, Input.Agent ?? "", Run.Channel, ct);
        Console.WriteLine($"evaluation {result.Id}: score {result.Score:0.##}, {result.Passed} of {result.Total} passed, model {result.Model}");
    }
}

public sealed record StartsInput(string Package = "", string Task = "", string Mappings = "", bool Check = false);

/// <summary>Starts a pass of the named mappings of another package's task, waits for its end and prints it; a refusal is printed and fails the run. With <c>check</c> it only asks whether the start would be allowed and prints the answer.</summary>
[RunnerTask("starts")]
public sealed class Starts : RunnerJob<StartsInput, NoProgress, NoSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        if (!Input.Check)
        {
            await StartPass.RunAsync(Run, Input.Package, Input.Task, Input.Mappings, ct);
            return;
        }
        var refusal = await Run.StartRefusalAsync(Input.Package, Input.Task, new Dictionary<string, string> { ["run_all"] = "true", ["mappings"] = Input.Mappings }, ct);
        Console.WriteLine(refusal is null ? "would start" : $"would refuse: {refusal}");
    }
}

/// <summary>The call both jobs that start a pass make, with the words the tests read.</summary>
internal static class StartPass
{
    public static async Task RunAsync(IRun run, string package, string task, string mappings, CancellationToken ct)
    {
        var inputs = new Dictionary<string, string> { ["run_all"] = "true", ["mappings"] = mappings };
        try
        {
            var ended = await run.StartTaskAsync(package, task, inputs, ct);
            Console.WriteLine($"started {ended.RunId:D} ended {ended.Outcome}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.WriteLine($"refused: {ex.Message}");
            throw;
        }
    }
}

public sealed record PassInput(bool RunAll = false, IReadOnlyList<string>? Mappings = null);

/// <summary>
/// Stands in for a replication's task: prints the mappings of its pass. The mapping <c>slow</c> waits for the stop request; <c>chain</c> starts a pass of <c>orders</c> of its own package's task, as a run it started would.
/// </summary>
[RunnerTask("erp")]
public sealed class Pass : RunnerJob<PassInput, NoProgress, NoSlots>
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        var mappings = Input.Mappings ?? [];
        Console.WriteLine($"pass of {string.Join(",", mappings)}");
        if (mappings.Contains("slow"))
        {
            Console.WriteLine("ready");
            await Task.Delay(Timeout.Infinite, ct);
        }

        if (mappings.Contains("chain")) await StartPass.RunAsync(Run, Run.Package, Run.Task, "[\"orders\"]", ct);
    }
}
