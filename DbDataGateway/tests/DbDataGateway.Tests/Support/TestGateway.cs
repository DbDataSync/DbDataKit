using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Server.State;
using DbDataKit.State;
using DbDataKit.Testing.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;

[assembly: AssemblyFixture(typeof(TestFolderStates))]

namespace DbDataGateway.Tests.Support;

/// <summary>
/// Builds the gateway host the way <see cref="GatewayHost.Build"/> does, on a state of the test's own on the run's engine when nothing in the test's
/// settings (arguments, configuration files, environment, the test's own configuration) names a state engine. The database belongs to the
/// gateway's data directory while the directory is used (<see cref="TestFolderStates"/>), so an instance started again on the same directory finds what the first
/// one wrote, and two instances on one directory share it as a group's state. A test that names an engine keeps it.
/// </summary>
public static class TestGateway
{
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null, Action<IServiceCollection>? overrideServices = null, Func<GatewayOptions, ListenerChoice>? chooseListeners = null)
    {
        return GatewayHost.Build(args, builder =>
        {
            configure?.Invoke(builder);
            if (!string.IsNullOrWhiteSpace(builder.Configuration[$"{GatewayOptions.SectionName}:State:Engine"])) return;
            var database = TestFolderStates.For(builder.Configuration[$"{GatewayOptions.SectionName}:DataDirectory"]);
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{GatewayOptions.SectionName}:State:Engine"] = database.Engine,
                [$"{GatewayOptions.SectionName}:State:Connection"] = database.Connection,
            });
        }, overrideServices, chooseListeners);
    }

    /// <summary>
    /// The state of the gateway on <paramref name="dataDirectory"/>, the one <see cref="Build"/> names for it, opened by <see cref="GatewayState.Open"/>
    /// apart from a host: to read what a host wrote, or to test a store over the gateway's state. A gateway that a test started on SQLite keeps its
    /// <c>state.db</c> in the directory (a server engine keeps nothing there): that file is its state.
    /// </summary>
    public static StateDatabase StateOf(string dataDirectory, TimeProvider? time = null) =>
        GatewayState.Open(dataDirectory, File.Exists(GatewayState.PathIn(dataDirectory)) ? new StateSettings("sqlite") : TestFolderStates.For(dataDirectory).ResolvedSettings, time: time);

    /// <summary>The arguments that name the state of the gateway on <paramref name="dataDirectory"/>, for <c>server run</c> on the command line.</summary>
    public static string[] StateArguments(string dataDirectory)
    {
        var database = TestFolderStates.For(dataDirectory);
        return [$"--{GatewayOptions.SectionName}:State:Engine={database.Engine}", $"--{GatewayOptions.SectionName}:State:Connection={database.Connection}"];
    }

    /// <summary>
    /// Adds the <c>state:</c> section naming the state of the gateway on <paramref name="dataDirectory"/> to its <c>server.yaml</c> (made when there
    /// is none, left alone when it has one), so the command line's verbs on that directory (<c>identity</c>, <c>state</c>, <c>server run</c>) find
    /// the database a host there uses.
    /// </summary>
    public static void WriteState(string dataDirectory)
    {
        var file = GatewayConfigFile.PathIn(dataDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var text = File.Exists(file) ? File.ReadAllText(file) : "";
        if (text.StartsWith("state:", StringComparison.Ordinal) || text.Contains("\nstate:", StringComparison.Ordinal)) return;   // written already
        if (text.Length > 0 && !text.EndsWith('\n')) text += "\n";
        File.WriteAllText(file, text + TestFolderStates.For(dataDirectory).Yaml);
    }

    /// <summary>
    /// The pairing codes of the gateway on <paramref name="dataDirectory"/> where the gateway reads them: a gateway on a server engine is a group,
    /// which keeps its codes in its state; a gateway alone on SQLite keeps them in <c>pairing-codes.json</c> in the directory.
    /// </summary>
    public static PairingFiles PairingFilesOf(string dataDirectory)
    {
        var state = StateOf(dataDirectory);
        return new(GatewayConfigFile.PathIn(dataDirectory), Path.Combine(dataDirectory, "pairing-codes.json"), GatewayState.IsGroup(state) ? state : null);
    }

    /// <summary>The settings of the state of the gateway on <paramref name="dataDirectory"/> (the password as an <c>env:</c> reference), for a command or a host given them.</summary>
    public static StateSettings SettingsOf(string dataDirectory) => TestFolderStates.For(dataDirectory).Settings;
}
