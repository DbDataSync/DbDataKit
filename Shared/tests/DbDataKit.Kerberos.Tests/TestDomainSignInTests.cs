using System.Net.Sockets;
using DbDataKit.Connections;
using DbDataKit.Connections.Postgres;
using DbDataKit.Testing;
using Npgsql;

namespace DbDataKit.Kerberos.Tests;

/// <summary>
/// Against testenv's Samba AD domain controller and the PostgreSQL beside it (<c>testenv/samba-ad/postgres-gss.sh</c>, GSSAPI only): a connection
/// that names a Kerberos account makes this test process sign in to the domain as it with MIT's kinit, and PostgreSQL lets the account's role in;
/// a child's ticket made by kinit holds the account's ticket and no key.
/// </summary>
public class TestDomainSignInTests
{
    private static readonly KerberosActor Admin = new("person", "admin");

    private static async Task<KerberosProcessAccount.Source> MakeAsync(MemorySecrets store, List<KerberosAuditEntry> audit)
    {
        var accounts = new KerberosAccounts("runner", store, store);
        // with the SPN too: the process has one keytab, which the Windows sign-in's tests accept tickets with when they run after this one
        await accounts.SetAsync(new KerberosAccountRequest("etl", TestDomain.ServiceAccount, TestDomain.Domain, [TestDomain.Kdc], ["HTTP/" + TestDomain.SpnHost]), TestDomain.Password, Admin, audit.Add, CancellationToken.None);
        return new KerberosProcessAccount.Source(accounts, KerberosActor.System("runner"), audit.Add);
    }

    /// <summary>The PostgreSQL that signs in with GSSAPI only, or a skip (a failure when the domain is required) naming how to start it.</summary>
    private static (string Host, int Port) Postgres()
    {
        var value = TestDomain.Variable("POSTGRES");
        var host = value[..value.LastIndexOf(':')];
        var port = int.Parse(value[(value.LastIndexOf(':') + 1)..], System.Globalization.CultureInfo.InvariantCulture);
        try
        {
            using var probe = new TcpClient();
            probe.Connect(host, port);
        }
        catch (SocketException ex)
        {
            var start = $"start the PostgreSQL of the test domain (testenv/samba-ad/postgres-gss.sh) and name it in /etc/hosts (127.0.0.1 {host}): {host}:{port} does not answer ({ex.SocketErrorCode})";
            if (TestDomain.Required) throw new InvalidOperationException(start, ex);
            Assert.Skip(start);
        }
        return (host, port);
    }

    [Fact]
    public async Task A_postgres_connection_that_names_a_kerberos_account_signs_in_with_gssapi_as_the_accounts_role()
    {
        MitTools.Require("kinit");
        var (host, port) = Postgres();
        var audit = new List<KerberosAuditEntry>();
        // the one process-wide account of this test process: no other test of this assembly signs the process in
        KerberosProcessAccount.Current.Configure(await MakeAsync(new MemorySecrets(), audit));

        var definition = new ConnectionDefinition
        {
            Name = "wh",
            Engine = DbDataKit.Dialect.EngineNames.Postgres,
            Address = new AddressSpec { Host = host, Port = port, Database = "postgres" },
            Tls = new TlsSpec { Encrypt = false, Verify = false },
            Auth = new LoginSpec { Mode = AuthMode.Integrated, KerberosAccount = "etl" },
        };
        using var login = new ResolvedLogin(LoginRole.Default, AuthMode.Integrated, "test") { KerberosAccount = "etl" };
        var text = new PostgresComposer().Compose(new ConnectionContext { Definition = definition, Login = login });
        Assert.DoesNotContain("Password", text, StringComparison.OrdinalIgnoreCase);

        await using var connection = new NpgsqlConnection(text);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select current_user", connection);
        Assert.Equal(TestDomain.ServiceAccount, (string?)await command.ExecuteScalarAsync());
        Assert.Contains(audit, e => e.Verb == KerberosAccounts.ReadVerb && Purpose(e) == "The connection 'wh'");
        Assert.Equal($"{TestDomain.ServiceAccount}@{TestDomain.Realm}", KerberosProcessAccount.Current.SignedIn!.Principal);
    }

    [Fact]
    public async Task Kinit_writes_a_childs_ticket_cache_with_the_accounts_ticket_and_the_folder_holds_no_key()
    {
        MitTools.Require("kinit", "klist");
        var source = await MakeAsync(new MemorySecrets(), []);
        using var ticket = await KerberosTicket.GetAsync(source, "etl", "the task scripts/prod/run", null, CancellationToken.None);
        Assert.Equal(["ccache", "krb5.conf"], Directory.EnumerateFiles(ticket.Folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        var environment = ticket.Environment.ToDictionary(p => p.Key, p => p.Value);
        var tickets = MitTools.Run("klist", "", null, environment);
        Assert.Contains($"{TestDomain.ServiceAccount}@{TestDomain.Realm}", tickets);
        Assert.Contains($"krbtgt/{TestDomain.Realm}@{TestDomain.Realm}", tickets);
        // a renewal replaces the cache with another ticket of the same account
        await ticket.RefreshAsync(CancellationToken.None);
        Assert.Contains($"krbtgt/{TestDomain.Realm}@{TestDomain.Realm}", MitTools.Run("klist", "", null, environment));
    }

    private static string? Purpose(KerberosAuditEntry entry) =>
        entry.Detail is null ? null : System.Text.Json.JsonDocument.Parse(entry.Detail).RootElement.TryGetProperty("purpose", out var p) ? p.GetString() : null;
}
