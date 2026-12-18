using DbDataKit.Testing;

namespace DbDataKit.Kerberos.Tests;

/// <summary>
/// One Kerberos account per process (<see cref="KerberosProcessAccount"/>), and the ticket a child process gets (<see cref="KerberosTicket"/>), with a
/// fake KDC for making the accounts and a sign-in step that writes the cache in place of kinit. The domain's own kinit is in <see cref="TestDomainSignInTests"/>.
/// </summary>
public sealed class KerberosSignInTests : IAsyncDisposable
{
    private const string Password = "Sentinel-Pw-91c2";
    private static readonly KerberosActor Admin = new("person", "admin");

    private readonly FakeKdc _etl = new("EXAMPLE.COM", "svc-etl", Password);
    private readonly FakeKdc _reports = new("EXAMPLE.COM", "svc-reports", Password);
    private readonly MemorySecrets _store = new();
    private readonly List<KerberosAuditEntry> _audit = [];
    private readonly Dictionary<string, string> _variables = new(StringComparer.Ordinal);
    private readonly List<(string Keytab, string Principal, string Cache)> _signIns = [];

    public async ValueTask DisposeAsync()
    {
        await _etl.DisposeAsync();
        await _reports.DisposeAsync();
    }

    private KerberosAccounts Accounts => new("runner", _store, _store);

    private KerberosProcessAccount.Source Source => new(Accounts, KerberosActor.System("runner"), _audit.Add);

    private async Task Make(string name, FakeKdc kdc) =>
        await Accounts.SetAsync(new KerberosAccountRequest(name, kdc.Account, "example.com", [kdc.Address], []), Password, Admin, _ => { }, CancellationToken.None);

    // in place of kinit: the keytab must exist when it is called; the cache gets a line naming the principal
    private Task SignIn(string keytab, string config, string principal, string cache, CancellationToken ct)
    {
        Assert.True(File.Exists(keytab), "the keytab is there for the sign-in");
        Assert.True(File.Exists(config), "krb5.conf is there for the sign-in");
        _signIns.Add((keytab, principal, cache));
        File.WriteAllText(cache, $"ticket of {principal} #{_signIns.Count}");
        return Task.CompletedTask;
    }

    private KerberosProcessAccount Process(Func<string, string?>? given = null) =>
        new((name, value) => _variables[name] = value, given ?? (name => _variables.GetValueOrDefault(name)), SignIn);

    [Fact]
    public async Task A_process_signs_in_as_one_account_and_refuses_a_second_naming_both()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "a keytab is written on Linux only");
        await Make("etl", _etl);
        await Make("reports", _reports);
        using var process = Process();
        process.Configure(Source);

        var first = process.Use("etl", "The connection 'wh'");
        Assert.Equal(("etl", "svc-etl@EXAMPLE.COM", "svc-etl"), (first.Name, first.Principal, first.Account));
        // the library reads the keytab and the cache from the process's environment; kinit got the first ticket
        Assert.True(MemoryBackedStorage.IsMemoryBacked(_variables[KerberosVariables.ClientKeytab]["FILE:".Length..]));
        Assert.Equal("FILE:" + Assert.Single(_signIns).Cache, _variables[KerberosVariables.Cache]);
        Assert.Contains(_audit, e => e.Verb == KerberosAccounts.ReadVerb && e.Account == "etl" && Purpose(e) == "The connection 'wh'");

        // the same account again is the same sign-in
        Assert.Same(first, process.Use("ETL", "The connection 'stage'"));
        Assert.Single(_signIns);

        var refused = Assert.Throws<KerberosAccountConflictException>(() => process.Use("reports", "The connection 'crm'"));
        Assert.Contains("'reports' (svc-reports@EXAMPLE.COM)", refused.Message);
        Assert.Contains("'etl' (svc-etl@EXAMPLE.COM)", refused.Message);
        Assert.Contains("The connection 'crm'", refused.Message);
        Assert.Contains("The connection 'wh'", refused.Message);
        Assert.Single(_signIns);

        // the keytab's folder goes with the process
        var keytab = _variables[KerberosVariables.ClientKeytab]["FILE:".Length..];
        process.Dispose();
        Assert.False(File.Exists(keytab));
    }

    [Fact]
    public async Task Two_names_of_one_principal_are_one_account()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "a keytab is written on Linux only");
        await Make("etl", _etl);
        await Make("etl-copy", _etl);
        using var process = Process();
        process.Configure(Source);
        var first = process.Use("etl", "The state login");
        Assert.Same(first, process.Use("etl-copy", "The connection 'wh'"));
        Assert.Single(_signIns);
    }

    [Fact]
    public void A_task_process_signs_in_only_as_the_account_its_runner_gave_it()
    {
        var given = new Dictionary<string, string> { [KerberosVariables.Account] = "etl", [KerberosVariables.Principal] = "svc-etl@EXAMPLE.COM" };
        using var process = Process(name => given.GetValueOrDefault(name));
        Assert.Equal("svc-etl", process.Use("etl", "The connection 'wh'").Account);
        var refused = Assert.Throws<KerberosAccountConflictException>(() => process.Use("reports", "The connection 'crm'"));
        Assert.Contains("'etl' (svc-etl@EXAMPLE.COM) for the ticket cache its runner gave it", refused.Message);
        Assert.Contains("'reports'", refused.Message);
        Assert.Empty(_signIns);
    }

    [Fact]
    public void A_process_with_no_accounts_and_no_ticket_says_so()
    {
        using var process = Process();
        var refused = Assert.Throws<InvalidOperationException>(() => process.Use("etl", "The connection 'wh'"));
        Assert.Contains("holds no Kerberos accounts and was given no ticket", refused.Message);
    }

    [Fact]
    public async Task A_childs_ticket_is_a_cache_and_krb5_conf_and_never_the_keytab()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "a keytab is written on Linux only");
        await Make("etl", _etl);
        string folder;
        using (var ticket = await KerberosTicket.GetAsync(Source, "ETL", "the task scripts/prod/run", SignIn, CancellationToken.None))
        {
            folder = ticket.Folder;
            Assert.True(MemoryBackedStorage.IsMemoryBacked(folder));
            Assert.Equal(["ccache", "krb5.conf"], Directory.EnumerateFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            Assert.Equal("ticket of svc-etl@EXAMPLE.COM #1", File.ReadAllText(ticket.CachePath));
            // the keytab was in a folder of its own, gone before the child starts
            var signIn = Assert.Single(_signIns);
            Assert.False(File.Exists(signIn.Keytab));
            Assert.False(Directory.Exists(Path.GetDirectoryName(signIn.Keytab)));

            Assert.Equal(
                new[] { KerberosVariables.Account, KerberosVariables.Principal, KerberosVariables.Config, KerberosVariables.Cache }.Order(StringComparer.Ordinal),
                ticket.Environment.Keys.Order(StringComparer.Ordinal));
            Assert.Equal("FILE:" + ticket.CachePath, ticket.Environment[KerberosVariables.Cache]);

            await ticket.RefreshAsync(CancellationToken.None);
            Assert.Equal("ticket of svc-etl@EXAMPLE.COM #2", File.ReadAllText(ticket.CachePath));
            Assert.Equal(["ccache", "krb5.conf"], Directory.EnumerateFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            // each ticket is one read of the keytab, in the audit with what it was for
            Assert.Equal(2, _audit.Count(e => e.Verb == KerberosAccounts.ReadVerb && Purpose(e) == "the task scripts/prod/run"));
        }

        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void A_connection_string_names_its_account_with_a_key_the_driver_never_sees()
    {
        var rest = KerberosConnectionString.Take("Host=db;Database=d;Kerberos Account=state", out var account);
        Assert.Equal("state", account);
        Assert.DoesNotContain("kerberos", rest, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Database=d", rest, StringComparison.OrdinalIgnoreCase);

        const string plain = "Server=db;Database=d;Integrated Security=true";
        Assert.Same(plain, KerberosConnectionString.Take(plain, out var none));
        Assert.Null(none);
    }

    private static string? Purpose(KerberosAuditEntry entry) =>
        entry.Detail is null ? null : System.Text.Json.JsonDocument.Parse(entry.Detail).RootElement.TryGetProperty("purpose", out var p) ? p.GetString() : null;
}
