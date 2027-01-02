using System.Net;
using DbDataKit.Cli;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// <c>setup invite</c> and the console's join route: the command makes a token row and prints the <c>pair</c> command once, refuses what it cannot make,
/// and the route answers a server that has no sign-in (a request that is not a join is a 400, never a 401).
/// </summary>
public sealed class ConsoleJoinsTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-console-joins-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        TestFolders.Delete(directory);
    }

    private async Task<(int Exit, string Out, string Err, IDictionary<string, object?> Data)> Run(params string[] args)
    {
        var (o, e) = (new StringWriter(), new StringWriter());
        var context = new CliContext(o, e, TextReader.Null);
        var exit = await TestConsole.RunAsync([.. args, "--repo", directory], context);
        return (exit, o.ToString(), e.ToString(), context.Data);
    }

    [Fact]
    public async Task Setup_invite_makes_a_command_for_each_of_the_ODBC_proxy_s_two_programs()
    {
        _ = ConsoleHost.Certificate(directory);
        foreach (var (product, program) in new[] { ("proxy-x64", "dbdatakit-proxy-x64"), ("proxy-x32", "dbdatakit-proxy-x32") })
        {
            var made = await Run("setup", "invite", product, "--url", "https://console.example.com:7800");
            Assert.True(made.Exit == 0, made.Err);
            Assert.StartsWith($"{program} pair --host https://console.example.com:7802 --token ", (string)made.Data["command"]!);
        }
        Assert.Equal(["proxy-x32", "proxy-x64"], new StateJoinTokenStore(TestConsole.StateOf(directory)).All().Select(r => r.Product).Order());
        var refused = await Run("setup", "invite", "proxy");
        Assert.Equal(CliExit.Usage, refused.Exit);
        Assert.Contains("gateway, runner, workspace, proxy-x64 or proxy-x32", refused.Err);
    }

    [Fact]
    public async Task Setup_invite_prints_the_pair_command_once_and_keeps_only_the_token_s_verifier()
    {
        // the command pins the suite's root, which the console's authority holds
        var root = (string)(await Run("trust", "status")).Data["root"]!;

        var made = await Run("setup", "invite", "runner", "--role", "operator", "--group", "night", "--minutes", "30", "--url", "https://console.example.com:7800");
        Assert.True(made.Exit == 0, made.Err);
        var command = (string)made.Data["command"]!;
        // a server joins at the console's listener for peers, two ports above the address the command was made for
        Assert.StartsWith("dbdatakit-runner pair --host https://console.example.com:7802 --token ", command);
        Assert.EndsWith($"--suite-root {root}", command);
        Assert.Equal(root, (string)made.Data["suite_root"]!);
        var token = command.Split(' ')[5];
        Assert.NotNull(JoinTokens.Normalize(token));
        // the same join as the text of a join request, which the host service writes into the server's host folder
        var requestFile = Path.Combine(directory, "request-copy.yaml");
        File.WriteAllText(requestFile, (string)made.Data["request"]!);
        var request = JoinRequestFile.Read(requestFile)!;
        Assert.Equal(("https://console.example.com:7802", root, JoinTokens.Normalize(token)),
            (request.Console.GetLeftPart(UriPartial.Authority), Thumbprints.Format(request.SuiteRoot), request.Token));

        var record = new StateJoinTokenStore(TestConsole.StateOf(directory)).All().Single();
        Assert.Equal((made.Data["token_id"], "runner", "night", JoinTokens.VerifierFor(token)), ((object?)record.Id, record.Product, record.Group, record.Verifier));
        Assert.True(ServerRoles.Allows(record.Ceiling, ServerRole.Operator) && !ServerRoles.Allows(record.Ceiling, ServerRole.Admin));
        Assert.InRange(record.ExpiresAt - record.MadeAt, TimeSpan.FromMinutes(29), TimeSpan.FromMinutes(31));
        var audit = new AuditLog(TestConsole.StateOf(directory), ConsoleState.ServiceId).Read(new AuditQuery(VerbPrefix: ConsoleJoins.InviteVerb));
        Assert.DoesNotContain(token, Assert.Single(audit).Entry.Detail);

        Assert.Contains("only a server on this machine reaches", (await Run("setup", "invite", "gateway", "--url", "https://localhost:7800")).Out);
        Assert.Equal(CliExit.Usage, (await Run("setup", "invite", "store")).Exit);
        Assert.Equal(CliExit.Usage, (await Run("setup", "invite", "runner", "--minutes", "2000")).Exit);
        Assert.Equal(CliExit.Usage, (await Run("setup", "invite", "runner", "--role", "chief")).Exit);
        Assert.Equal(CliExit.Usage, (await Run("setup", "invite", "runner", "--url", "http://console:7800")).Exit);

        // a console started with its listener for peers on another port: the command names the port --peers-url gives, on the console's host only
        var elsewhere = await Run("setup", "invite", "runner", "--url", "https://console.example.com:7800", "--peers-url", "https://console.example.com:9443");
        Assert.True(elsewhere.Exit == 0, elsewhere.Err);
        Assert.StartsWith("dbdatakit-runner pair --host https://console.example.com:9443 --token ", (string)elsewhere.Data["command"]!);
        var otherHost = await Run("setup", "invite", "runner", "--url", "https://console.example.com:7800", "--peers-url", "https://other.example.com:9443");
        Assert.Equal(CliExit.Usage, otherHost.Exit);
        Assert.Contains("--peers-url", otherHost.Err);
    }

    [Fact]
    public async Task Setup_names_the_console_s_machine_as_the_one_zone_s_vault_node_when_its_host_asks_and_the_policy_names_none()
    {
        _ = ConsoleHost.Certificate(directory);
        var path = Path.Combine(ConsoleSettings.VolumeOf(directory), DbDataKit.Trust.TrustPolicy.FileName);
        Assert.Null(DbDataKit.Trust.TrustPolicy.ReadFile(path).VaultNodeOn("console-1.example.com"));

        // the host of the console's machine makes its own token with --vault-node: the policy then names that machine for zone main
        var made = await Run("setup", "invite", "host", "--machine", "console-1.example.com", "--vault-node", "--url", "https://console.example.com:7800");
        Assert.Equal(CliExit.Ok, made.Exit);
        Assert.Equal(true, made.Data["vault_node"]);
        Assert.Contains("names console-1.example.com as the machine of the OpenBao node of zone 'main'", made.Out);
        var policy = DbDataKit.Trust.TrustPolicy.ReadFile(path);
        Assert.Equal(DbDataKit.Trust.TrustPolicy.DefaultZone, policy.VaultNodeOn("console-1.example.com")?.Zone.Name);

        // a policy that names its nodes already is left as it is
        var again = await Run("setup", "invite", "host", "--machine", "console-2.example.com", "--vault-node", "--url", "https://console.example.com:7800");
        Assert.Equal(false, again.Data["vault_node"]);
        Assert.Contains("names the vault nodes of zone 'main' already: console-1.example.com", again.Out);
        Assert.Null(DbDataKit.Trust.TrustPolicy.ReadFile(path).VaultNodeOn("console-2.example.com"));

        // a policy with zones names each zone's nodes itself
        await File.WriteAllTextAsync(path, "schema: trust-policy/1\nzones:\n  - name: work\n    vault: {nodes: [{machine: runner-1.example.com}]}\n", TestContext.Current.CancellationToken);
        var zoned = await Run("setup", "invite", "host", "--machine", "console-1.example.com", "--vault-node", "--url", "https://console.example.com:7800");
        Assert.Contains("names zones, and each names the machines of its own vault nodes", zoned.Out);
        Assert.Null(DbDataKit.Trust.TrustPolicy.ReadFile(path).VaultNodeOn("console-1.example.com"));

        // only a machine's token names a vault node
        Assert.Equal(CliExit.Usage, (await Run("setup", "invite", "runner", "--vault-node")).Exit);
    }

    [Fact]
    public async Task A_command_whose_secret_key_it_may_not_open_ends_with_the_refusal_and_exit_code_1()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix modes");
        // the same refusal as a key another account owns (root running the console's command): a key file others can read, which any account can make
        var variables = new Dictionary<string, string> { [DbDataKit.State.SuiteEnvironment.FolderVariable(ConsoleSettings.ServiceName)] = directory };
        string? Environment(string name) => variables.TryGetValue(name, out var value) ? value : null;
        _ = ConsoleSecrets.Open(directory, Environment);
        var key = Directory.EnumerateFiles(Path.Combine(directory, "secrets", "keys"), "*.key").First();
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(key,UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);

        var (o, e) = (new StringWriter(), new StringWriter());
        var exit = await ConsoleCli.RunAsync(["secret", "list", "--recovery"], new CliContext(o, e, TextReader.Null), Environment);
        Assert.Equal(1, exit);
        Assert.Contains($"The secret key file '{key}' is readable or writable by others", e.ToString());
    }

    [Fact]
    public void A_join_request_text_that_is_not_a_request_is_refused_naming_the_file_and_left_nowhere()
    {
        var path = Path.Combine(directory, "join-request.yaml");
        var ex = Assert.Throws<JoinRequestFileException>(() => JoinRequestFile.WriteText(path, "schema: something-else\n"));
        Assert.Contains(path, ex.Message);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task The_join_route_answers_without_a_sign_in_on_the_listener_for_peers_only()
    {
        // the console's log, shown when the answer is not the one expected
        var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), log.Enqueue, webRoot: Path.Combine(directory, "none"));
        await app.StartAsync();
        try
        {
            using var http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true }) { BaseAddress = new Uri(app.Urls.First()) };
            // the people's listener does not serve the join
            using (var people = await http.PostAsync(JoinEndpoint.Path, new StringContent("{}", System.Text.Encoding.UTF8, "application/json")))
                Assert.Equal(HttpStatusCode.NotFound, people.StatusCode);
            var peers = new UriBuilder(app.Urls.First()) { Port = app.Services.GetRequiredService<ConsolePeersListener>().Port, Path = JoinEndpoint.Path }.Uri;
            using var response = await http.PostAsync(peers, new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode} {body}; the console's log: {string.Join(Environment.NewLine, log)}");
            Assert.Contains("not a join", body);
            Assert.NotNull(app.Services.GetRequiredService<ConsoleJoins>());
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
