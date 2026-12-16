using DbDataKit.Cli;
using DbDataKit.Monitoring;
using DbDataKit.State;
using DbDataKit.State.Cli;
using DbDataKit.Testing.State;
using DbDataKit.Web;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.State;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataGateway.Tests.Hosting;

/// <summary>
/// The snapshot verbs on the gateway's command line (plan 29b X04b): the state of a gateway (its group's notifications and pairing codes, among the modules of the serving layer) survives <c>state export</c> and
/// <c>state import</c> into a fresh database on PostgreSQL and SQL Server. <c>state move</c> writes the <c>state:</c> section of the gateway's <c>server.yaml</c> (the shared section, plan 29b C07).
/// </summary>
public sealed class StateSnapshotVerbTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("ddk-gateway-snap").FullName;
    private readonly TestStateDatabases databases = new();

    public void Dispose()
    {
        databases.Dispose();
        try { Directory.Delete(root, true); } catch (IOException) { }
    }

    private string Dir(string name) => Path.Combine(root, name);

    private static async Task<(int Exit, string Out, string Error)> Run(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var exit = await Cli.RunAsync(args, new CliContext(output, error, TextReader.Null));
        return (exit, output.ToString(), error.ToString());
    }

    /// <summary>The gateway's data directory with the <c>state:</c> section of its <c>server.yaml</c> naming the database.</summary>
    private static void Configure(string directory, TestStateDatabase database)
    {
        Directory.CreateDirectory(GatewayConfigFile.DirectoryIn(directory));
        File.WriteAllText(GatewayConfigFile.PathIn(directory), database.Yaml);
    }

    private static StateDatabase OpenState(string directory, TestStateDatabase database) => GatewayState.Open(directory, database.ResolvedSettings);

    private static string Password(TestStateDatabase database) => Environment.GetEnvironmentVariable(database.PasswordVariable) ?? "";

    [Theory]
    [MemberData(nameof(TestEngines.ServerNames), MemberType = typeof(TestEngines))]
    public async Task Export_then_import_into_a_fresh_database_starts_the_gateway_with_the_same_group_state(string engine)
    {
        var sourceDatabase = databases.Add("source", engine);
        var targetDatabase = databases.Add("target", engine);

        Configure(Dir("source"), sourceDatabase);
        var source = OpenState(Dir("source"), sourceDatabase);
        var feed = new NotificationFeedStore(source, GatewayState.ServiceId);
        feed.Raise(NotificationKinds.CertificateExpiring, "the certificate ends soon");
        feed.Raise(NotificationKinds.CertificateExpired, "the certificate ended");
        new PairingFiles(Path.Combine(Dir("source"), "server.yaml"), Group: source).Codes().Create(ServerRoles.Close(ServerRole.Admin), "console");
        var expected = feed.List().Select(n => n.Message).ToList();

        var export = await Run("state", "export", "--to", Dir("snapshot"), "--repo", Dir("source"), "--include-secrets-check");
        Assert.True(export.Exit == 0, export.Out + export.Error);
        Assert.Contains("trust.", export.Out);

        Configure(Dir("target"), targetDatabase);
        var import = await Run("state", "import", "--from", Dir("snapshot"), "--repo", Dir("target"));
        Assert.True(import.Exit == 0, import.Out + import.Error);
        Assert.Contains("Start the gateway as usual", import.Out);

        var target = OpenState(Dir("target"), targetDatabase);
        Assert.Equal(expected, new NotificationFeedStore(target, GatewayState.ServiceId).List().Select(n => n.Message).ToList());
        Assert.Equal(1, new PairingFiles(Path.Combine(Dir("target"), "server.yaml"), Group: target).Codes().Pending());

        Assert.Equal(0, (await Run("state", "verify", "--snapshot", Dir("snapshot"))).Exit);
        var against = await Run("state", "verify", "--snapshot", Dir("snapshot"), "--db", "--repo", Dir("target"));
        Assert.True(against.Exit == 0, against.Out + against.Error);
        var other = await Run("state", "verify", "--other-engine", engine, "--other-connection", sourceDatabase.Connection, "--repo", Dir("target"));
        Assert.True(other.Exit == 0, other.Out + other.Error);

        // the password is in no output and no file of the snapshot
        var everything = string.Join("\n", export.Out, export.Error, import.Out, import.Error, against.Out, other.Out, TestFiles.EverythingUnder(Dir("snapshot")));
        Assert.DoesNotContain(Password(sourceDatabase), everything);
        Assert.DoesNotContain(Password(targetDatabase), everything);
    }

    [Theory]
    [MemberData(nameof(TestEngines.ServerNames), MemberType = typeof(TestEngines))]
    public async Task State_move_to_another_database_writes_the_state_section_of_the_gateways_server_yaml_and_the_gateway_then_reads_it(string engine)
    {
        var sourceDatabase = databases.Add("source", EngineNames.Postgres);
        var target = databases.Add("target", engine);
        Configure(Dir("source"), sourceDatabase);
        OpenState(Dir("source"), sourceDatabase).OpenConnection().Dispose();

        var moved = await Run("state", "move", "--to-engine", engine, "--to-connection", target.Connection, "--yes", "--repo", Dir("source"));

        Assert.True(moved.Exit == 0, moved.Out + moved.Error);
        var text = File.ReadAllText(GatewayConfigFile.PathIn(Dir("source")));
        Assert.Contains($"engine: {engine}", text);
        Assert.Contains($"Password=env:{target.PasswordVariable}", text);
        Assert.DoesNotContain(Password(target), text);
        var read = GatewayConfiguration.LoadState(Dir("source"));
        Assert.Equal(engine == EngineNames.SqlServer ? StateEngineIds.SqlServer : StateEngineIds.Postgres, read.Settings.EngineId);
        Assert.Equal(StateSourceKind.File, read.Sources.Engine.Kind);
    }

    /// <summary>A gateway on <paramref name="database"/> whose state holds a signing key made with one key and whose secret store holds the group's key <paramref name="storeKey"/> (null: none).</summary>
    private static void SeedSigningKey(string directory, TestStateDatabase database, byte[] madeWith, byte[]? storeKey)
    {
        Configure(directory, database);
        var state = OpenState(directory, database);
        new DbDataKit.Identity.SigningKeys(state, new DbDataKit.Identity.KeySigningKeyProtector(madeWith)).Current();
        state.OpenConnection().Dispose();
        if (storeKey is null) return;
        var options = GatewayConfiguration.LoadOptions(directory);
        options.DataDirectory = directory;
        using var value = DbDataKit.Secrets.SecretValue.From(Convert.ToBase64String(storeKey));
        DbDataGateway.Server.Secrets.SecretsRuntime.OpenStore(options).SetAsync(DbDataKit.Secrets.SecretName.Parse(DbDataGateway.Server.State.GroupSessionKey.Secret), value).GetAwaiter().GetResult();
    }

    [Theory]
    [MemberData(nameof(TestEngines.ServerNames), MemberType = typeof(TestEngines))]
    public async Task State_move_stops_before_the_settings_change_when_the_secret_store_cannot_decrypt_a_signing_key(string engine)
    {
        var source = databases.Add("source", EngineNames.Postgres);
        var target = databases.Add("target", engine);
        SeedSigningKey(Dir("source"), source, System.Security.Cryptography.RandomNumberGenerator.GetBytes(32), System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var before = File.ReadAllText(GatewayConfigFile.PathIn(Dir("source")));

        var moved = await Run(MoveArguments(engine, target));

        Assert.Equal(StateExit.MoveFailed, moved.Exit);
        Assert.Contains("signing_key", moved.Error);
        Assert.Equal(before, File.ReadAllText(GatewayConfigFile.PathIn(Dir("source"))));
    }

    [Theory]
    [MemberData(nameof(TestEngines.ServerNames), MemberType = typeof(TestEngines))]
    public async Task State_move_goes_through_when_the_secret_store_holds_the_key_that_protected_the_signing_key(string engine)
    {
        var source = databases.Add("source", EngineNames.Postgres);
        var target = databases.Add("target", engine);
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        SeedSigningKey(Dir("source"), source, key, key);

        var moved = await Run(MoveArguments(engine, target));

        Assert.True(moved.Exit == 0, moved.Out + moved.Error);
        Assert.Contains("Decrypting a sample", moved.Out);
    }

    private string[] MoveArguments(string engine, TestStateDatabase target) =>
        ["state", "move", "--to-engine", engine, "--to-connection", target.Connection, "--yes", "--repo", Dir("source")];
}
