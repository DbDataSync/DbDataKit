using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Host.Tests;

/// <summary>The host's master key, the key it derives for each service, and the host API's answers to one container.</summary>
public sealed class HostKeyTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("host-key-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public void The_master_key_is_made_once_closed_to_other_accounts_and_gives_each_service_a_key_of_its_own()
    {
        var folder = Path.Combine(root, "host-keys");
        var master = new HostMasterKey(folder);
        master.Ensure();

        var runner = master.ServiceKey("runner");
        var gateway = master.ServiceKey("gateway");
        Assert.Equal(32, runner.Length);
        Assert.NotEqual(runner, gateway);

        // the same at the next start: the services' key rings open again
        var again = new HostMasterKey(folder);
        again.Ensure();
        Assert.Equal(runner, again.ServiceKey("runner"));
        Assert.Single(Directory.GetFiles(folder, "*.key"));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));
            // a folder others may open is refused before any service gets a key
            File.SetUnixFileMode(folder, (UnixFileMode)0x1ED);
            Assert.Throws<KeyPermissionException>(() => new HostMasterKey(folder).Ensure());
        }
    }

    [Fact]
    public async Task An_exported_master_key_imported_on_another_host_gives_the_services_the_same_keys()
    {
        var first = new HostMasterKey(Path.Combine(root, "first"));
        first.Ensure();
        using var passphrase = SecretValue.From("correct horse battery staple");
        var file = Path.Combine(root, "master.key.yaml");
        Assert.Equal(1, first.Export(file, passphrase));
        Assert.StartsWith("# DbDataKit secret key backup", File.ReadAllText(file));

        // the second host made a master key of its own at its first start; the import replaces it as the one the keys come from
        var second = new HostMasterKey(Path.Combine(root, "second"));
        second.Ensure();
        Assert.NotEqual(first.ServiceKey("runner"), second.ServiceKey("runner"));
        await second.ImportAsync(file, passphrase, TestContext.Current.CancellationToken);
        Assert.Equal(first.ServiceKey("runner"), second.ServiceKey("runner"));

        using var wrong = SecretValue.From("not the passphrase it was made with");
        await Assert.ThrowsAsync<SecretStoreException>(() => new HostMasterKey(Path.Combine(root, "third")).ImportAsync(file, wrong, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_container_is_given_its_own_key_and_refused_another_service_s_whatever_it_claims()
    {
        var keys = new Dictionary<string, byte[]> { ["runner"] = RandomNumberGenerator.GetBytes(32), ["gateway"] = RandomNumberGenerator.GetBytes(32) };
        var api = new HostApi(s => (byte[])keys[s].Clone());

        var own = api.Answer("gateway", """{"api":1,"call":"key"}""");
        Assert.Equal(Convert.ToBase64String(keys["gateway"]), own["key"]!.GetValue<string>());
        var named = api.Answer("gateway", """{"api":1,"call":"key","service":"gateway"}""");
        Assert.Equal(Convert.ToBase64String(keys["gateway"]), named["key"]!.GetValue<string>());

        var other = api.Answer("gateway", """{"api":1,"call":"key","service":"runner"}""");
        Assert.Null(other["key"]);
        Assert.Equal("the endpoint of the gateway's container gives the gateway's key only, never the runner's", other["error"]!.GetValue<string>());

        Assert.Equal("this host speaks versions 1 and 2 of the host API, and the request names 3", api.Answer("gateway", """{"api":3,"call":"key"}""")["error"]!.GetValue<string>());
        Assert.Equal("the host API has no call 'nothing'", api.Answer("gateway", """{"api":2,"call":"nothing"}""")["error"]!.GetValue<string>());
        Assert.Equal("a request is one JSON object on a line", api.Answer("gateway", "key please")["error"]!.GetValue<string>());
    }

    [Fact]
    public void A_container_is_given_the_state_database_of_the_host_s_settings_with_no_login_and_null_when_they_name_none()
    {
        var api = new HostApi(_ => new byte[32]) { State = new HostStateDatabase(EngineNames.Postgres, "Host=db;Database=dbdatakit") };
        var state = api.Answer("runner", """{"api":1,"call":"state"}""")["state"]!;
        Assert.Equal(EngineNames.Postgres, state["engine"]!.GetValue<string>());
        Assert.Equal("Host=db;Database=dbdatakit", state["connection"]!.GetValue<string>());

        var none = new HostApi(_ => new byte[32]).Answer("runner", """{"api":1,"call":"state"}""");
        Assert.True(none.ContainsKey("state"));
        Assert.Null(none["state"]);
    }

    [Fact]
    public async Task A_service_asks_the_host_for_its_state_database_over_its_endpoint()
    {
        if (OperatingSystem.IsWindows()) return;
        var api = new HostApi(_ => new byte[32]) { State = new HostStateDatabase(EngineNames.SqlServer, "Server=db,1433;Database=dbdatakit;TrustServerCertificate=true") };
        var path = Path.Combine(root, "host.sock");
        using var listener = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
        listener.Bind(new System.Net.Sockets.UnixDomainSocketEndPoint(path));
        listener.Listen();
        // the relay's part: each connection to the socket is carried to the host, which answers it as the runner's
        var serve = Task.Run(async () =>
        {
            using var accepted = await listener.AcceptAsync(TestContext.Current.CancellationToken);
            await using var socket = new System.Net.Sockets.NetworkStream(accepted, ownsSocket: false);
            await using var host = api.Accept("runner");
            var up = socket.CopyToAsync(host, TestContext.Current.CancellationToken);
            var down = host.CopyToAsync(socket, TestContext.Current.CancellationToken);
            await Task.WhenAny(up, down);
        }, TestContext.Current.CancellationToken);

        var given = HostApiProtocol.GetState("unix:" + path, TimeSpan.FromSeconds(10));

        Assert.Equal(new HostGivenState(EngineNames.SqlServer, "Server=db,1433;Database=dbdatakit;TrustServerCertificate=true"), given);
        listener.Close();
        await Task.WhenAny(serve, Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_connection_is_answered_line_by_line_and_a_line_too_long_ends_it()
    {
        var api = new HostApi(_ => new byte[32]);
        await using var connection = api.Accept("runner");
        await connection.WriteAsync(Encoding.UTF8.GetBytes("{\"api\":1,\"call\":\"key\"}\n{\"api\":1,\"call\":\"nothing\"}\n"), TestContext.Current.CancellationToken);
        var reader = new StreamReader(connection);
        Assert.NotNull(JsonNode.Parse((await reader.ReadLineAsync(TestContext.Current.CancellationToken))!)!["key"]);
        Assert.NotNull(JsonNode.Parse((await reader.ReadLineAsync(TestContext.Current.CancellationToken))!)!["error"]);

        await using var flood = api.Accept("runner");
        try
        {
            await flood.WriteAsync(new byte[HostApiProtocol.MaxLine + 10], TestContext.Current.CancellationToken);
        }
        catch (IOException)
        {
            // the host closed the connection while the line was still being written
        }
        Assert.Equal(0, await flood.ReadAsync(new byte[16], TestContext.Current.CancellationToken));
    }
}
