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
            Assert.StartsWith($"{program} pair --host https://console.example.com:7800 --token - ", (string)made.Data["command"]!);
        }
        Assert.Equal(["proxy-x32", "proxy-x64"], new StateJoinTokenStore(TestConsole.StateOf(directory)).All().Select(r => r.Product).Order());
        var refused = await Run("setup", "invite", "proxy");
        Assert.Equal(CliExit.Usage, refused.Exit);
        Assert.Contains("gateway, runner, workspace, proxy-x64 or proxy-x32", refused.Err);
    }

    [Fact]
    public async Task Setup_invite_prints_the_pair_command_once_and_keeps_only_the_token_s_verifier()
    {
        Assert.Contains("has no certificate yet", (await Run("setup", "invite", "runner")).Err);   // before the console's first start
        var certificate = ConsoleHost.Certificate(directory);

        var made = await Run("setup", "invite", "runner", "--role", "operator", "--group", "night", "--minutes", "30", "--url", "https://console.example.com:7800");
        Assert.True(made.Exit == 0, made.Err);
        var command = (string)made.Data["command"]!;
        Assert.Equal($"dbdatakit-runner pair --host https://console.example.com:7800 --token - --console-thumbprint {Thumbprints.Format(PairingProof.CertificateFingerprint(certificate))}", command);
        // the command reads the token on standard input: it is printed on a line of its own
        var token = (string)made.Data["token"]!;
        Assert.NotNull(JoinTokens.Normalize(token));
        Assert.Contains($"It asks for the token; type or paste: {token}", made.Out);
        // the same join as the text of a join request, which the host service writes into the server's host folder
        var requestFile = Path.Combine(directory, "request-copy.yaml");
        File.WriteAllText(requestFile, (string)made.Data["request"]!);
        var request = JoinRequestFile.Read(requestFile)!;
        Assert.Equal(("https://console.example.com:7800", Thumbprints.Format(PairingProof.CertificateFingerprint(certificate)), JoinTokens.Normalize(token)),
            (request.Console.GetLeftPart(UriPartial.Authority), Thumbprints.Format(request.ConsoleThumbprint), request.Token));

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
    }

    [Fact]
    public void Setup_single_server_run_as_root_makes_the_join_token_as_the_console_s_account_and_reads_the_link_from_its_file()
    {
        // root on Linux runs setup single-server, and only the console's account opens the console's key ring: the token is made by the console's own
        // `setup invite --format json`, run as that account, and the join request is written from the text it gives
        _ = ConsoleHost.Certificate(directory);
        File.WriteAllText(ConsoleState.SettingsFileIn(directory), "listen: https://127.0.0.1:7800\n");
        var asked = new List<IReadOnlyList<string>>();
        var account = new ConsoleCommandAccount("dbdatakit-console", arguments =>
        {
            asked.Add(arguments);
            var (o, e) = (new StringWriter(), new StringWriter());
            var exit = TestConsole.RunAsync([.. arguments], new CliContext(o, e, TextReader.Null)).GetAwaiter().GetResult();
            return new ConsoleCommandResult(exit, o.ToString(), e.ToString());
        });
        var runnerFolder = Path.Combine(directory, "runner");
        var console = new ConsoleSingleServer(directory, TestConsole.Environment(directory, System.Environment.GetEnvironmentVariable), account);

        var path = console.WriteJoinRequest(new DbDataKit.Hosting.Cli.SetupMember(DbDataKit.Hosting.Startup.SuiteServices.Runner, "dbdatakit-runner", runnerFolder));
        Assert.Equal(["setup", "invite", "runner", "--url", "https://127.0.0.1:7800", "--repo", directory, "--format", "json"], Assert.Single(asked));
        var request = JoinRequestFile.Read(path)!;
        Assert.Equal("https://127.0.0.1:7800", request.Console.GetLeftPart(UriPartial.Authority));
        var record = new StateJoinTokenStore(TestConsole.StateOf(directory)).All().Single();
        Assert.Equal(JoinTokens.VerifierFor(request.Token), record.Verifier);
        Assert.True(ServerRoles.Allows(record.Ceiling, ServerRole.Admin));

        // the console deletes FIRST-RUN.txt when the first administrator signs up, so the file alone answers
        Assert.Contains("wrote no setup link", console.FirstAdministrator());
        File.WriteAllText(Path.Combine(directory, "FIRST-RUN.txt"), "Open https://127.0.0.1:7800/invite#abc once.\n");
        Assert.Contains("Open this link once to create the first administrator. It works once and ends after its lifetime (it is also in", console.FirstAdministrator());
        Assert.Single(asked);

        // a refusal from the console's own command names the account and what it said, and leaves no request behind
        var refusing = new ConsoleSingleServer(directory, TestConsole.Environment(directory, System.Environment.GetEnvironmentVariable),
            new ConsoleCommandAccount("dbdatakit-console", _ => new ConsoleCommandResult(1, "{\"errors\": [\"No state engine is named for the console.\"]}", "")));
        var workspaceFolder = Path.Combine(directory, "workspace");
        var refused = Assert.Throws<InvalidOperationException>(() => refusing.WriteJoinRequest(new DbDataKit.Hosting.Cli.SetupMember(DbDataKit.Hosting.Startup.SuiteServices.Workspace, "dbdatakit-workspace", workspaceFolder)));
        Assert.Contains($"made as dbdatakit-console, who owns {directory}, and that failed: No state engine is named for the console.", refused.Message);
        Assert.False(File.Exists(ServerJoin.RequestPath(workspaceFolder)));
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
        var exit = await ConsoleCli.RunAsync(["secret", "list"], new CliContext(o, e, TextReader.Null), Environment);
        Assert.Equal(1, exit);
        Assert.Contains($"The secret key file '{key}' is readable or writable by others", e.ToString());
    }

    [Fact]
    public void Setup_single_server_run_as_root_never_opens_the_console_s_store_for_its_certificate()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix modes");
        // the certificate's password is in the console's store, which root may not open: a store this process refuses (a key file others can read,
        // the same refusal as a key another account owns) must not stop the join, which the console's own command makes
        _ = ConsoleHost.Certificate(directory);
        File.WriteAllText(ConsoleState.SettingsFileIn(directory), "listen: https://127.0.0.1:7800\n");
        foreach (var key in Directory.EnumerateFiles(Path.Combine(directory, "secrets", "keys"), "*.key"))
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(key, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        Assert.Throws<DbDataKit.Secrets.Store.KeyPermissionException>(() => ConsoleHost.Certificate(directory));

        var request = JoinRequestFile.From("https://127.0.0.1:7800", Thumbprints.Format(new string('a', 64)), JoinTokens.Mint(new JoinScope("gateway", ServerRole.Admin), "test").Token).Text();
        var json = System.Text.Json.JsonSerializer.Serialize(new { data = new { request } });
        var console = new ConsoleSingleServer(directory, TestConsole.Environment(directory, System.Environment.GetEnvironmentVariable),
            new ConsoleCommandAccount("dbdatakit-console", _ => new ConsoleCommandResult(0, json, "")));
        var path = console.WriteJoinRequest(new DbDataKit.Hosting.Cli.SetupMember(DbDataKit.Hosting.Startup.SuiteServices.Gateway, "dbdatakit-gateway", Path.Combine(directory, "gateway")));
        Assert.Equal(request, File.ReadAllText(path));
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
    public async Task The_join_route_answers_without_a_sign_in()
    {
        var app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"));
        await app.StartAsync();
        try
        {
            using var http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true }) { BaseAddress = new Uri(app.Urls.First()) };
            using var response = await http.PostAsync(JoinEndpoint.Path, new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("not a join", await response.Content.ReadAsStringAsync());
            Assert.NotNull(app.Services.GetRequiredService<ConsoleJoins>());
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
