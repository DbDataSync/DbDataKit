using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.State.Cli.Tests;

/// <summary>A service in a host's container writes its state section from the state database the host names, with its own login and no password.</summary>
public sealed class HostStateSettingsTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("dbdatakit-hoststate-");

    public void Dispose() => _dir.Delete(true);

    private string SettingsFile => Path.Combine(_dir.FullName, "server.yaml");

    private static readonly StateScope Runner = new(Group: "main", Service: "dbdatakit-runner");

    private static Func<string, string?> InHost => name => name == HostApiProtocol.VariableName ? "unix:/tmp/dbdatakit-host/host.sock" : null;

    [Fact]
    public void The_runner_writes_the_host_s_database_with_its_own_login_its_schemas_and_a_reference_to_its_password()
    {
        File.WriteAllText(SettingsFile, "listen: https://0.0.0.0:7840   # pinned at the first start\n");
        var lines = new List<string>();

        var wrote = HostStateSettings.WriteIfMissing(new StateSettings(), SettingsFile, Runner, "dbdatakit-runner", InHost, lines.Add,
            () => new HostGivenState(EngineNames.Postgres, "Host=db.example.com;Port=5432;Database=dbdatakit"));

        Assert.True(wrote);
        var written = StateSettingsWriter.Load(SettingsFile);
        Assert.Equal(StateEngineIds.Postgres, written.EngineId);
        Assert.Equal("Host=db.example.com;Port=5432;Database=dbdatakit;Username=dbdatakit_runner_main;Password=secret:dbdatakit:server:state:host", written.ConnectionString);
        Assert.Equal("dbdatakit_runner_main_{module}", written.Namespaces.Default.Schema);
        Assert.Equal("dbdatakit_runner_main_registry", written.Namespaces.Registry.Schema);
        // the rest of the file stays as it was
        Assert.StartsWith("listen: https://0.0.0.0:7840   # pinned at the first start\n", File.ReadAllText(SettingsFile));
        var line = Assert.Single(lines);
        Assert.Contains("Wrote the state: section of", line);
        Assert.DoesNotContain("secret:dbdatakit:server:state:host;", line.Replace("Password=***", ""));

        // the same as state init --topology install writes for the runner: its next start finds the engine named and asks nothing
        Assert.False(HostStateSettings.WriteIfMissing(written, SettingsFile, Runner, "dbdatakit-runner", InHost, lines.Add, () => throw new InvalidOperationException("asked again")));
    }

    [Fact]
    public void On_sql_server_the_login_is_the_user_id_and_the_console_s_login_names_no_group()
    {
        var settings = HostStateSettings.SettingsFor(new HostGivenState(EngineNames.SqlServer, "Server=db,1433;Database=dbdatakit;TrustServerCertificate=true"), new StateSettings(),
            new StateScope(Group: "main", Service: "dbdatakit-console"), "dbdatakit-console");

        Assert.Equal(EngineNames.SqlServer, StateTopology.EngineName(settings.EngineId));
        Assert.Equal("Server=db,1433;Database=dbdatakit;TrustServerCertificate=true;User ID=dbdatakit_console;Password=secret:dbdatakit:server:state:host", settings.ConnectionString);
        Assert.Equal("dbdatakit_console_{module}", settings.Namespaces.Default.Schema);
    }

    [Fact]
    public void A_password_or_a_login_in_what_the_host_gives_is_refused_and_nothing_is_written()
    {
        var password = Assert.Throws<StateTopologyException>(() => HostStateSettings.WriteIfMissing(new StateSettings(), SettingsFile, Runner, "dbdatakit-runner", InHost, _ => { },
            () => new HostGivenState(EngineNames.Postgres, "Host=db;Database=dbdatakit;Password=hunter2")));
        Assert.Contains("a password in it (password=...)", password.Message);
        Assert.DoesNotContain("hunter2", password.Message);
        var login = Assert.Throws<StateTopologyException>(() => HostStateSettings.SettingsFor(new HostGivenState(EngineNames.SqlServer, "Server=db;User Id=sa"), new StateSettings(), Runner, "dbdatakit-runner"));
        Assert.Contains("names a login (user id=...); each service connects with its own login, here dbdatakit_runner_main", login.Message);
        Assert.False(File.Exists(SettingsFile));
    }

    [Fact]
    public void Nothing_is_asked_outside_a_host_s_container_when_the_state_is_named_or_when_the_host_names_none()
    {
        var asked = 0;
        HostGivenState? Ask() { asked++; return null; }

        Assert.False(HostStateSettings.WriteIfMissing(new StateSettings(), SettingsFile, Runner, "dbdatakit-runner", _ => null, _ => { }));
        Assert.False(HostStateSettings.WriteIfMissing(new StateSettings(EngineNames.Postgres, "Host=db"), SettingsFile, Runner, "dbdatakit-runner", InHost, _ => { }, Ask));
        Assert.Equal(0, asked);

        var lines = new List<string>();
        Assert.False(HostStateSettings.WriteIfMissing(new StateSettings(), SettingsFile, Runner, "dbdatakit-runner", InHost, lines.Add, Ask));
        Assert.Equal(1, asked);
        Assert.Contains("name no state database", Assert.Single(lines));
        Assert.False(File.Exists(SettingsFile));
    }

    [Fact]
    public void The_start_waits_for_the_login_s_password_until_it_is_stored_and_only_in_a_host_s_container()
    {
        var settings = new StateSettings(EngineNames.Postgres, "Host=db;Database=dbdatakit;Username=dbdatakit_runner_main;Password=secret:" + HostStateSettings.PasswordSecret);
        var looks = 0;
        ISecretResolver Store() => new SecretResolverChain([new EnvSecretProvider(_ => ++looks >= 3 ? "stored-login-pw-7f3a" : null)]);
        var lines = new List<string>();

        Assert.True(HostStateSettings.WaitForPassword(settings, Store, "dbdatakit-runner", InHost, lines.Add, TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        Assert.Equal(3, looks);
        var line = Assert.Single(lines);
        Assert.Contains("`dbdatakit-runner secret set dbdatakit:server:state:host` in this container stores it", line);

        // never stored: the wait runs out and the start goes on to name the secret it cannot read
        Assert.False(HostStateSettings.WaitForPassword(settings, () => new SecretResolverChain([new EnvSecretProvider(_ => null)]), "dbdatakit-runner", InHost, _ => { }, TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
        // outside a host's container, or with another reference, nothing waits
        Assert.True(HostStateSettings.WaitForPassword(settings, () => throw new InvalidOperationException("looked"), "dbdatakit-runner", _ => null, _ => { }));
        Assert.True(HostStateSettings.WaitForPassword(new StateSettings(EngineNames.Postgres, "Host=db;Password=env:PW"), () => throw new InvalidOperationException("looked"), "dbdatakit-runner", InHost, _ => { }));
    }
}
