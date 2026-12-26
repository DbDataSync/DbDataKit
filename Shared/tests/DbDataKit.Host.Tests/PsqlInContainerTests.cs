using System.Diagnostics;
using System.Text;
using Npgsql;

namespace DbDataKit.Host.Tests;

/// <summary>
/// psql in the state container as the way back runs it: a lock wait or a statement timeout stops with the message that names the statement, the
/// same as on an external PostgreSQL server, and keeps psql's output as the inner error. The fakes answer as psql does; the last test runs the
/// machine's own psql against <c>DBDATAKIT_TEST_POSTGRES</c> and skips without them.
/// </summary>
public sealed class PsqlInContainerTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // the limits take lines 1 and 2; the first statement ends on line 4 and the second on line 5
    private static readonly string[] Statements = ["SELECT 1\nFROM pg_database", "ALTER DATABASE \"dbdatakit\" RENAME TO \"dbdatakit_after_upgrade\"", "SELECT 3"];

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_statement_that_waits_for_a_lock_fails_naming_the_statement_with_psql_s_output_inside()
    {
        const string stderr = "psql:<stdin>:5: ERROR:  55P03: canceling statement due to lock timeout\nLOCATION:  ProcessInterrupts, postgres.c:3395\n";
        var psql = new PsqlInContainer(new Psql((_, _) => (3, "", stderr)), "state");

        var refused = await Assert.ThrowsAsync<HostUpgradeException>(() => psql.ExecuteAsync(Statements, Cancel));

        Assert.Equal(StateWayBackLimits.LockWaitMessage(Statements[1], StateWayBackLimits.LockWait, StateWayBackLimits.StateServer), refused.Message);
        Assert.StartsWith("`ALTER DATABASE \"dbdatakit\" RENAME TO \"dbdatakit_after_upgrade\"` waited more than 60 seconds", refused.Message);
        Assert.Contains("canceling statement due to lock timeout", refused.InnerException!.Message);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_query_that_runs_past_the_statement_limit_fails_naming_the_query()
    {
        const string stderr = "psql:<stdin>:3: ERROR:  57014: canceling statement due to statement timeout\nLOCATION:  ProcessInterrupts, postgres.c:3418\n";
        var psql = new PsqlInContainer(new Psql((_, _) => (3, "", stderr)), "state");

        var refused = await Assert.ThrowsAsync<HostUpgradeException>(() => psql.QueryAsync("SELECT datname FROM pg_database", Cancel));

        Assert.Equal($"`SELECT datname FROM pg_database` did not finish within 30 minutes on {StateWayBackLimits.StateServer}.", refused.Message);
        Assert.Contains("statement timeout", refused.InnerException!.Message);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_password_in_the_statement_is_left_out_of_the_message()
    {
        const string stderr = "psql:<stdin>:3: ERROR:  55P03: canceling statement due to lock timeout\n";
        var psql = new PsqlInContainer(new Psql((_, _) => (3, "", stderr)), "state");

        var refused = await Assert.ThrowsAsync<HostUpgradeException>(() => psql.ExecuteAsync(["ALTER ROLE runner LOGIN PASSWORD 'SCRAM-SHA-256$secret'"], Cancel));

        Assert.Contains("ALTER ROLE runner LOGIN PASSWORD '...'", refused.Message);
        Assert.DoesNotContain("secret", refused.Message);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task Any_other_failure_gives_psql_s_output()
    {
        const string stderr = "psql:<stdin>:4: ERROR:  42P04: database \"dbdatakit_before_upgrade\" already exists\n";
        var psql = new PsqlInContainer(new Psql((_, _) => (3, "", stderr)), "state");

        var refused = await Assert.ThrowsAsync<HostUpgradeException>(() => psql.ExecuteAsync(Statements, Cancel));

        Assert.StartsWith("psql in the state container exited with 3: psql:<stdin>:4: ERROR:  42P04: database", refused.Message);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task With_a_real_psql_a_rollback_that_waits_for_a_lock_fails_naming_the_statement()
    {
        var admin = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_POSTGRES");
        if (string.IsNullOrEmpty(admin)) Assert.Skip("DBDATAKIT_TEST_POSTGRES names no PostgreSQL server");
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/psql")) Assert.Skip("the machine has no psql in /usr/bin");
        var server = new NpgsqlConnectionStringBuilder(admin) { Pooling = false };
        var database = "dbdatakit_upgrade_" + Guid.NewGuid().ToString("N")[..8];
        await Sql(server.ConnectionString, $"CREATE DATABASE {database}");
        try
        {
            var wayBack = new PostgresWayBack(new PsqlInContainer(new Psql((command, input) => Run(server, command, input)), "state"), database);
            await wayBack.TakeAsync(Cancel);

            // another session holds a lock on the state database's entry until it ends its transaction
            await using var holder = new NpgsqlConnection(server.ConnectionString);
            await holder.OpenAsync(Cancel);
            await using var held = await holder.BeginTransactionAsync(Cancel);
            await using (var comment = new NpgsqlCommand($"COMMENT ON DATABASE {database} IS 'held by the test'", holder, held))
                await comment.ExecuteNonQueryAsync(Cancel);

            var refused = await Assert.ThrowsAsync<HostUpgradeException>(() => wayBack.RestoreAsync(Cancel));
            Assert.StartsWith($"`ALTER DATABASE \"{database}\" RENAME TO \"{database}_after_upgrade\"` waited more than 60 seconds for a lock", refused.Message);
            Assert.Contains("lock timeout", refused.InnerException!.Message);
            await held.RollbackAsync(Cancel);
        }
        finally
        {
            foreach (var name in new[] { database, database + "_before_upgrade", database + "_after_upgrade" })
                await Sql(server.ConnectionString, $"DROP DATABASE IF EXISTS {name} WITH (FORCE)");
        }
    }

    // runs the machine's psql with the container's options against the test server: its login in place of the container's account, and a lock
    // wait of 2 seconds in place of the way back's 60, so the test does not wait a minute
    private static (int, string, string) Run(NpgsqlConnectionStringBuilder server, IReadOnlyList<string> command, string input)
    {
        var start = new ProcessStartInfo("/usr/bin/psql") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        for (var i = 1; i < command.Count; i++)
        {
            if (command[i] == "-U") { i++; continue; }
            start.ArgumentList.Add(command[i]);
        }
        foreach (var (option, value) in new[] { ("-h", server.Host!), ("-p", server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("-U", server.Username!) })
        {
            start.ArgumentList.Add(option);
            start.ArgumentList.Add(value);
        }
        start.Environment["PGPASSWORD"] = server.Password;
        using var process = Process.Start(start)!;
        process.StandardInput.Write(input.Replace($"SET lock_timeout = '{(int)StateWayBackLimits.LockWait.TotalSeconds}s'", "SET lock_timeout = '2s'", StringComparison.Ordinal));
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout.Result, stderr);
    }

    private static async Task Sql(string connection, params string[] statements)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(Cancel);
        foreach (var statement in statements)
        {
            await using var command = new NpgsqlCommand(statement, db);
            await command.ExecuteNonQueryAsync(Cancel);
        }
    }

    /// <summary>A container platform whose one container answers psql with <paramref name="answer"/>, given the command and its standard input.</summary>
    private sealed class Psql(Func<IReadOnlyList<string>, string, (int, string, string)> answer) : IServiceContainers
    {
        public string Name => "fake";

        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, ReadOnlyMemory<byte> input, CancellationToken cancel)
        {
            Assert.Equal("psql", command[0]);
            Assert.Equal(["-f", "-"], command.TakeLast(2));
            return Task.FromResult(answer(command, Encoding.UTF8.GetString(input.Span)));
        }

        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, CancellationToken cancel) => throw new NotSupportedException();

        public Task<ServiceImage?> ImageAsync(string image, CancellationToken cancel) => throw new NotSupportedException();

        public Task PullAsync(string image, CancellationToken cancel) => throw new NotSupportedException();

        public Task<IReadOnlyList<ServiceContainer>> ListAsync(string host, CancellationToken cancel) => throw new NotSupportedException();

        public Task<ServiceContainer?> FindAsync(string name, CancellationToken cancel) => throw new NotSupportedException();

        public Task<string> CreateAsync(ServiceContainerSpec spec, CancellationToken cancel) => throw new NotSupportedException();

        public Task<string> CreateAsync(StateContainerSpec spec, CancellationToken cancel) => throw new NotSupportedException();

        public Task StartAsync(string id, CancellationToken cancel) => throw new NotSupportedException();

        public Task StopAsync(string id, int seconds, CancellationToken cancel) => throw new NotSupportedException();

        public Task RemoveAsync(string id, CancellationToken cancel) => throw new NotSupportedException();
    }
}
