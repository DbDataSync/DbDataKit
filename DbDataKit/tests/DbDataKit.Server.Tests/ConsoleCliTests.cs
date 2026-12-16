using System.Text.Json.Nodes;
using DbDataKit.Server;
using DbDataKit.Cli;
using DbDataKit.State;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Server.Tests;

/// <summary>The console's command line (plan 13, U07): the shared grammar, and <c>user list|invite</c> over the same state database the server uses.</summary>
public sealed class ConsoleCliTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-console-cli-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        TestFolders.Delete(directory);
    }

    private async Task<(int Exit, string Out, string Err, IDictionary<string, object?> Data)> Run(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var context = new CliContext(o, e, TextReader.Null);
        // the state variables name the database of the console in the directory; every other variable is the process's
        var exit = await ConsoleCli.Router(TestConsole.Environment(directory, Environment.GetEnvironmentVariable)).RunAsync(args, context);
        return (exit, o.ToString(), e.ToString(), context.Data);
    }

    [Fact]
    public async Task The_console_has_the_shared_nouns_and_its_own_user_noun()
    {
        var help = await Run("help");
        Assert.Equal(0, help.Exit);
        foreach (var noun in new[] { "server", "user", "service", "health" })
            Assert.Contains(noun, help.Out);
    }

    [Fact]
    public async Task State_grants_prints_the_statements_a_login_needs_for_the_consoles_modules_and_only_for_servers()
    {
        var runtime = await Run("state", "grants", "--login", "console_svc", "--engine", EngineNames.Postgres);
        Assert.Equal(0, runtime.Exit);
        Assert.Contains("GRANT USAGE ON SCHEMA dbdatakit_identity TO console_svc;", runtime.Out);
        Assert.Contains("GRANT USAGE ON SCHEMA dbdatakit_notifications TO console_svc;", runtime.Out);
        Assert.DoesNotContain("CREATE", runtime.Out);
        Assert.DoesNotContain("dbdatakit_definitions", runtime.Out);   // a module the console does not use

        var migrate = await Run("state", "grants", "--login", "console_admin", "--engine", EngineNames.SqlServer, "--migrate");
        Assert.Equal(0, migrate.Exit);
        Assert.Contains("GRANT CREATE TABLE, CREATE SCHEMA TO [console_admin];", migrate.Out);

        Assert.Equal(2, (await Run("state", "grants", "--login", "x; DROP TABLE y", "--engine", EngineNames.Postgres)).Exit);
        var own = await Run("state", "grants", "--engine", EngineNames.Postgres);   // no --login: the console's own login
        Assert.Equal(0, own.Exit);
        Assert.Contains("-- login dbdatakit_console", own.Out);
        Assert.Contains("TO dbdatakit_console;", own.Out);
        var named = await Run("state", "grants", "--login", "svc");   // the engine the environment names
        Assert.Equal(0, named.Exit);
        Assert.Matches(@"TO (svc|\[svc\]);", named.Out);   // PostgreSQL names the login bare, SQL Server in brackets
    }

    [Fact]
    public async Task State_show_and_test_read_the_consoles_state_and_create_nothing()
    {
        // before the first start: nothing there, and nothing made by asking
        var empty = await Run("state", "show", "--repo", directory);
        Assert.Equal(0, empty.Exit);
        // the test's SQL Server database is made before the test, so there the modules are not registered yet rather than not created
        Assert.Matches("not created yet|not registered", empty.Out);
        Assert.Contains("identity", empty.Out);
        // on a server engine the password is read through the console's secret store, which makes its folder; the state itself is not made
        Assert.Equal(0L, TestFolderStates.For(directory).Tables("%"));
        Assert.False(File.Exists(Path.Combine(directory, "state.db")));

        // after it: every module of the console at its version
        TestConsole.StateOf(directory).OpenConnection().Dispose();
        var shown = await Run("state", "show", "--repo", directory);
        Assert.Equal(0, shown.Exit);
        Assert.Matches(@"identity\s+.*registered v\d+\s+current", shown.Out);
        Assert.Matches(@"notifications\s+.*registered v\d+\s+current", shown.Out);
        Assert.Equal(0, Convert.ToInt32(shown.Data["pending_migrations"]));

        var tested = await Run("state", "test", "--repo", directory);
        Assert.Equal(0, tested.Exit);
        Assert.Contains("nothing is pending", tested.Out);

        Assert.Equal(2, (await Run("state", "test", "--repo", directory, "--bogus")).Exit);
        Assert.Equal(DbDataKit.State.Cli.StateExit.Settings, (await Run("state", "test", "--repo", directory, "--engine", EngineNames.Oracle)).Exit);
        // a server engine with no connection: no variable names one
        Assert.Equal(DbDataKit.State.Cli.StateExit.Settings, await ConsoleCli.Router(_ => null).RunAsync(["state", "show", "--repo", directory, "--engine", EngineNames.Postgres], new CliContext(TextWriter.Null, TextWriter.Null, TextReader.Null)));
    }

    [Fact]
    public async Task A_wrong_start_is_refused_with_the_usage_exit_code()
    {
        Assert.Equal(2, (await Run("server", "run", "--repo", directory, "--listen", "http://localhost:1")).Exit);
        Assert.Equal(2, (await Run("server", "run", "--repo", directory, "--bogus")).Exit);
        Assert.Equal(2, (await Run("user", "invite", "--repo", directory, "--email", "x@example.com", "--role", "emperor")).Exit);
        Assert.Equal(1, (await Run("user", "invite", "--repo", directory, "--user", "nobody")).Exit);
    }

    [Fact]
    public async Task An_invitation_can_be_printed_before_the_console_has_ever_started_and_is_good()
    {
        var made = await Run("user", "invite", "--repo", directory, "--email", "Grace@Example.com", "--role", "viewer", "--url", "https://console.example:8480/");
        Assert.Equal(0, made.Exit);
        var url = (string)made.Data["url"]!;
        Assert.StartsWith("https://console.example:8480/invite#", url);

        var code = url.Split('#')[1];
        var invites = new IdentityInviteStore(TestConsole.StateOf(directory));
        var found = invites.Find(code);
        Assert.NotNull(found);
        Assert.Equal(UserRole.Viewer, found!.Role);
        Assert.Equal("Grace@Example.com", found.Email);                // the address the invitation was made for: the new account's key
    }

    [Fact]
    public async Task A_new_users_invitation_must_say_whose_it_is_and_an_address_an_account_holds_is_refused()
    {
        // plan 13a U16: the address is how one person is one account whichever way they sign in
        var nobody = await Run("user", "invite", "--repo", directory);
        Assert.Equal(2, nobody.Exit);
        Assert.Contains("--email", nobody.Err);
        Assert.Equal(2, (await Run("user", "invite", "--repo", directory, "--email", "a@example.com", "--user", "x")).Exit);

        var users = new IdentityUserStore(TestConsole.StateOf(directory));
        var ada = users.CreateUser("Ada", "ada@example.com", UserRole.Admin, emailVerified: true);
        var taken = await Run("user", "invite", "--repo", directory, "--email", "ADA@example.com");
        Assert.Equal(1, taken.Exit);
        Assert.Contains("already belongs to 'Ada'", taken.Err);
        Assert.Contains(ada.Id, taken.Err);                              // and says how to give her another way in
        Assert.Equal(0, (await Run("user", "invite", "--repo", directory, "--user", ada.Id)).Exit);
    }

    [Fact]
    public async Task An_administrator_sets_a_users_address_from_the_command_line_and_a_held_address_is_refused()
    {
        var users = new IdentityUserStore(TestConsole.StateOf(directory));
        var old = users.CreateUser("Old", "typed@example.com", UserRole.Admin);         // made before addresses were keyed: shown, never matched
        var ada = users.CreateUser("Ada", "ada@example.com", UserRole.Viewer, emailVerified: true);

        var listed = await Run("user", "list", "--repo", directory);
        Assert.Contains("typed@example.com (not verified", listed.Out);

        Assert.Equal(0, (await Run("user", "set-email", "--repo", directory, "--user", old.Id, "--email", "Old@Example.com")).Exit);
        Assert.True(users.Get(old.Id)!.EmailVerified);
        var taken = await Run("user", "set-email", "--repo", directory, "--user", old.Id, "--email", "ada@example.com");
        Assert.Equal(1, taken.Exit);
        Assert.Contains("already used by another account", taken.Err);
        Assert.Equal("Old@Example.com", users.Get(old.Id)!.Email);
        Assert.Equal(2, (await Run("user", "set-email", "--repo", directory, "--user", ada.Id)).Exit);
        Assert.Equal(1, (await Run("user", "set-email", "--repo", directory, "--user", "nobody", "--email", "n@example.com")).Exit);
    }

    [Fact]
    public async Task The_user_list_shows_who_can_sign_in_and_says_so_when_nobody_can()
    {
        var empty = await Run("user", "list", "--repo", directory);
        Assert.Equal(0, empty.Exit);
        Assert.Contains("No user yet", empty.Out);

        var users = new IdentityUserStore(TestConsole.StateOf(directory));
        var ada = users.CreateUser("Ada", "ada@example.com", UserRole.Admin);
        users.AddCredential(ada.Id, CredentialMethods.Passkey, "cred-1", "key", label: "Passkey");

        var list = await Run("user", "list", "--repo", directory);
        Assert.Contains("Ada  Admin  enabled  1 way(s) to sign in", list.Out);
        var row = Assert.Single((IEnumerable<Dictionary<string, object?>>)list.Data["users"]!);
        Assert.Equal("Ada", row["name"]);
        Assert.Equal(1, row["credentials"]);
    }

    [Fact]
    public void People_open_the_console_at_the_public_address_which_defaults_to_the_listen_address_or_localhost_where_that_is_every_address()
    {
        Assert.Equal("https://console.example:8480/", new ConsoleSettings(directory, new Uri("https://console.example:8480")).Public.AbsoluteUri);
        Assert.Equal("https://localhost:8480/", new ConsoleSettings(directory, new Uri("https://0.0.0.0:8480")).Public.AbsoluteUri);
        Assert.Equal("https://console.example/", new ConsoleSettings(directory, new Uri("https://0.0.0.0:8480"), new Uri("https://console.example")).Public.AbsoluteUri);
    }

    [Fact]
    public async Task A_public_address_that_is_not_https_is_refused()
    {
        Assert.Equal(2, (await Run("server", "run", "--repo", directory, "--public-url", "http://console.example")).Exit);
    }

    [Fact]
    public async Task The_identity_homes_client_secret_is_read_from_the_consoles_store_and_the_variable_flag_is_refused_naming_where_it_goes()
    {
        var refused = await Run("server", "run", "--repo", directory, "--identity-home", "https://home.example", "--identity-client", "console", "--identity-secret-env", "HOME_SECRET");
        Assert.Equal(2, refused.Exit);
        Assert.Contains("--identity-secret-env", refused.Err);
        Assert.Contains($"secret set {IdentityHomeSettings.ClientSecretName} --stdin", refused.Err);
        Assert.Equal("dbdatakit:server:identity:home-client-secret", IdentityHomeSettings.ClientSecretName.ToString());

        Assert.Null(ConsoleSecrets.HomeClientSecret(directory, _ => null));
        using (var value = DbDataKit.Secrets.SecretValue.From("the-home-secret"))
            await ConsoleSecrets.Open(directory, _ => null).SetAsync(IdentityHomeSettings.ClientSecretName, value);
        Assert.Equal("the-home-secret", ConsoleSecrets.HomeClientSecret(directory, _ => null));
    }

    [Fact]
    public async Task The_directory_comes_from_the_variable_when_there_is_no_option()
    {
        Assert.Equal(directory, ConsoleSettings.DefaultDirectory(v => v == ConsoleSettings.DirectoryVariable ? directory : null));
        Assert.EndsWith(Path.Combine("dbdatakit-console", "server"), ConsoleSettings.DefaultDirectory(_ => null));
        Assert.EndsWith(Path.Combine("dbdatakit-console", "identity"), IdentityHostSettings.DefaultDirectory(_ => null));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Service_check_runs_the_checks()
    {
        var check = await Run("service", "check");
        Assert.Contains("service.installed", check.Out);
        Assert.Contains("Check: ", check.Out);
    }

    [Fact]
    public async Task The_service_noun_prints_a_systemd_unit_that_runs_the_console()
    {
        var unit = await Run("service", "unit", "--name", "dbdatakit");
        Assert.Equal(0, unit.Exit);
        Assert.Contains("server run", unit.Out);
        Assert.Contains("dbdatakit", unit.Out);
    }
}
