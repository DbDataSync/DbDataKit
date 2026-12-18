using DbDataKit.Connections;
using DbDataKit.Kerberos;
using DbDataKit.Monitoring;
using DbDataKit.Runner.Connections;
using DbDataKit.Runner.Scheduler;
using DbDataKit.Secrets;
using DbDataKit.State;
using DbDataKit.Testing;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Runner.Execution.Tests;

/// <summary>
/// A task whose connections sign in with a Kerberos account, with the real executor and a real process: the process gets that account's ticket cache
/// and krb5.conf and never the keytab, and a task whose connections name two accounts is refused before a process exists, naming both.
/// The accounts are made with a fake KDC; the sign-in step writes the cache in place of kinit (the domain's own kinit is in the Kerberos suite).
/// </summary>
public sealed class KerberosTaskTests : IAsyncDisposable
{
    private const string Package = ExecutorHarness.Package;
    private const string Password = "Sentinel-Pw-4d7e";

    private readonly FakeKdc _etl = new("EXAMPLE.COM", "svc-etl", Password);
    private readonly FakeKdc _reports = new("EXAMPLE.COM", "svc-reports", Password);
    private readonly MemorySecrets _store = new();
    private readonly List<KerberosAuditEntry> _audit = [];
    private readonly List<string> _keytabs = [];

    public static TheoryData<string> Engines => ExecutionEngines.Engines;

    public async ValueTask DisposeAsync()
    {
        await _etl.DisposeAsync();
        await _reports.DisposeAsync();
    }

    private KerberosAccounts Accounts => new("runner", _store, _store);

    private async Task Make(string name, FakeKdc kdc) =>
        await Accounts.SetAsync(new KerberosAccountRequest(name, kdc.Account, "example.com", [kdc.Address], []), Password, new KerberosActor("person", "admin"), _ => { }, CancellationToken.None);

    private Task SignIn(string keytab, string config, string principal, string cache, CancellationToken ct)
    {
        _keytabs.Add(keytab);
        File.WriteAllText(cache, $"ticket of {principal}");
        return Task.CompletedTask;
    }

    private static ConnectionDefinition Integrated(string name, string account) => new()
    {
        Name = name,
        Engine = EngineNames.Postgres,
        Address = new AddressSpec { Host = "db.example.com", Database = "d" },
        Auth = new LoginSpec { Mode = AuthMode.Integrated, KerberosAccount = account },
    };

    private RunnerSlotResolver Resolver(StateDatabase database, IRedactor redactor) => new(
        new DefinitionPublisher(database, RunnerPackages.Kinds(), new PayloadStore(database), "runner"),
        new InMemoryConnectionCatalog([Integrated("wh", "etl"), Integrated("wh_too", "ETL"), Integrated("crm", "reports")]),
        new SecretResolverChain([new EnvSecretProvider(_ => null)]),
        redactor,
        kerberos: new KerberosProcessAccount.Source(Accounts, KerberosActor.System("runner"), _audit.Add),
        signIn: SignIn);

    private static void Bind(StateDatabase database, string slot, string connection) =>
        new DefinitionPublisher(database, RunnerPackages.Kinds(), new PayloadStore(database), "runner").Bind("prod", "integration", Package, slot, connection, "test");

    [Theory, MemberData(nameof(Engines))]
    public async Task A_task_process_gets_the_ticket_cache_of_its_account_and_never_the_keytab(string engine)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "a keytab is written on Linux only, and the test reads /proc");
        await Make("etl", _etl);
        using var h = new ExecutorHarness(engine, s => s.Slots = Resolver);
        var resolver = Resolver(h.Database, h.Redactor);
        Bind(h.Database, "src", "wh");
        Bind(h.Database, "dst", "wh_too");                // a second connection of the same account is one account
        ConnectionSlot[] slots = [new("src", EngineNames.Postgres, null), new("dst", EngineNames.Postgres, null)];
        var request = (await h.ScriptRequest("kerberos-hold.sh")) with { ConnectionHandles = resolver.Handles(new TaskRef(Package, "prod", "run"), slots), Slots = slots, CancellationGrace = TimeSpan.FromMilliseconds(300) };

        // a keytab the runner's own process might use is not inherited by the task
        var before = (Environment.GetEnvironmentVariable(KerberosVariables.Keytab), Environment.GetEnvironmentVariable(KerberosVariables.ClientKeytab));
        Environment.SetEnvironmentVariable(KerberosVariables.Keytab, "FILE:/dev/shm/runner-own.keytab");
        Environment.SetEnvironmentVariable(KerberosVariables.ClientKeytab, "FILE:/dev/shm/runner-own.keytab");
        using var cancel = new CancellationTokenSource();
        Task<TaskRunResult> run;
        try
        {
            run = h.Executor.RunAsync(request, cancel.Token);
            await h.WaitForLog(request.RunId!.Value, "ready");
        }
        finally
        {
            Environment.SetEnvironmentVariable(KerberosVariables.Keytab, before.Item1);
            Environment.SetEnvironmentVariable(KerberosVariables.ClientKeytab, before.Item2);
        }

        var pid = await h.PidOf(request.RunId.Value);
        var environ = (await File.ReadAllTextAsync($"/proc/{pid}/environ")).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(e => e.Split('=', 2)).ToDictionary(p => p[0], p => p.Length > 1 ? p[1] : "");
        Assert.False(environ.ContainsKey(KerberosVariables.Keytab));
        Assert.False(environ.ContainsKey(KerberosVariables.ClientKeytab));
        Assert.Equal("etl", environ[KerberosVariables.Account]);
        Assert.Equal("svc-etl@EXAMPLE.COM", environ[KerberosVariables.Principal]);
        var cache = environ[KerberosVariables.Cache]["FILE:".Length..];
        Assert.Equal("ticket of svc-etl@EXAMPLE.COM", await File.ReadAllTextAsync(cache));
        Assert.Equal(Path.GetDirectoryName(cache), Path.GetDirectoryName(environ[KerberosVariables.Config]));
        Assert.True(MemoryBackedStorage.IsMemoryBacked(cache));

        // what the process sees beside its cache: the cache and krb5.conf, and the keytab the sign-in read is gone
        var log = h.Log(request.RunId.Value).Select(l => l.Message).ToList();
        Assert.Equal(["file: ccache", "file: krb5.conf"], log.Where(l => l.StartsWith("file: ", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.Contains("account: etl", log);
        Assert.False(File.Exists(Assert.Single(_keytabs)));
        Assert.Contains(_audit, e => e.Verb == KerberosAccounts.ReadVerb && e.Account == "etl");

        await cancel.CancelAsync();
        var result = await run;
        Assert.Equal(TaskEndState.Stopped, result.End.State);
        Assert.False(Directory.Exists(Path.GetDirectoryName(cache)));   // the ticket goes with the run
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_task_whose_connections_name_two_accounts_is_refused_naming_both_before_a_process_starts(string engine)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "a keytab is written on Linux only");
        await Make("etl", _etl);
        await Make("reports", _reports);
        using var h = new ExecutorHarness(engine, s => s.Slots = Resolver);
        var resolver = Resolver(h.Database, h.Redactor);
        Bind(h.Database, "src", "wh");
        Bind(h.Database, "dst", "crm");
        ConnectionSlot[] slots = [new("src", EngineNames.Postgres, null), new("dst", EngineNames.Postgres, null)];
        var request = (await h.ScriptRequest("kerberos-hold.sh")) with { ConnectionHandles = resolver.Handles(new TaskRef(Package, "prod", "run"), slots), Slots = slots };

        var result = await h.Executor.RunAsync(request);

        Assert.Equal(TaskEndState.Failed, result.End.State);
        Assert.Null(result.ExitCode);                                            // no process
        var message = result.End.Failure!.Message;
        Assert.Contains("'etl' (SVC-ETL@EXAMPLE.COM, for the slot 'src' (connection 'wh'))", message, StringComparison.Ordinal);
        Assert.Contains("'reports' (SVC-REPORTS@EXAMPLE.COM, for the slot 'dst' (connection 'crm'))", message, StringComparison.Ordinal);
        Assert.Empty(_keytabs);                                                  // no keytab was read
    }
}
