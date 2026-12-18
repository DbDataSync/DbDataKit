using System.Security.Cryptography.X509Certificates;
using DbDataKit.State;
using DbDataKit.Testing.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

[assembly: AssemblyFixture(typeof(TestFolderStates))]

namespace DbDataKit.Server;   // the parent namespace of both console test projects, which compile this one file

/// <summary>
/// The console and the identity host as the tests build them: on a state of the test's own on the run's engine (<see cref="TestFolderStates"/>, one database
/// per directory while the directory is used) when the test's settings name none, so a console started again on its directory, and a command run on it, find
/// what it wrote. A test that names a state keeps it.
/// </summary>
public static class TestConsole
{
    public static WebApplication Build(ConsoleSettings settings, X509Certificate2 certificate, Action<string> log, string? webRoot = null, Action<IServiceCollection>? configure = null) =>
        ConsoleHost.Build(settings.State is null ? settings with { State = TestFolderStates.For(settings.Directory).Settings } : settings, certificate, log, webRoot, configure);

    public static WebApplication Build(IdentityHostSettings settings, X509Certificate2 certificate, Action<string> log, Action<IServiceCollection>? configure = null) =>
        IdentityHost.Build(settings.State is null ? settings with { State = TestFolderStates.For(settings.Directory).Settings } : settings, certificate, log, configure);

    /// <summary>
    /// A Workspace server in this process, on the database of its directory when neither its settings nor its <c>server.yaml</c> name a state: the
    /// <c>state:</c> section is written into its <c>server.yaml</c> as well, so what reads the folder (its pairing codes, a command) finds the same state.
    /// </summary>
    public static WebApplication Build(DbDataWorkspace.Server.WorkspaceSettings settings, X509Certificate2 certificate, Action<string> log)
    {
        if (settings.State is not null) return DbDataWorkspace.Server.WorkspaceServer.Build(settings, certificate, log);
        var file = Path.Combine(settings.Directory, "server.yaml");
        var (named, keys) = StateSettingsWriter.LoadSection(file);
        if (!keys.Contains("engine"))
        {
            System.IO.Directory.CreateDirectory(settings.Directory);
            named = TestFolderStates.For(settings.Directory).Settings;
            new StateSettingsWriter().Write(file, named);
        }

        return DbDataWorkspace.Server.WorkspaceServer.Build(settings with { State = named }, certificate, log);
    }

    /// <summary>The console's state in <paramref name="directory"/>, opened by <see cref="ConsoleState.Open"/> on the database <see cref="Build(ConsoleSettings, X509Certificate2, Action{string}, string?, Action{IServiceCollection}?)"/> names for it.</summary>
    public static StateDatabase StateOf(string directory) => ConsoleState.Open(directory, TestFolderStates.For(directory).ResolvedSettings);

    /// <summary>The identity host's state in <paramref name="directory"/>, on the database the identity host there uses.</summary>
    public static StateDatabase IdentityStateOf(string directory) => IdentityHostState.Open(directory, TestFolderStates.For(directory).ResolvedSettings);

    /// <summary>The settings of the state of the console in <paramref name="directory"/> (the password as an <c>env:</c> reference).</summary>
    public static StateSettings SettingsOf(string directory) => TestFolderStates.For(directory).Settings;

    /// <summary>
    /// An environment for the console's command line on <paramref name="directory"/>: the state variables name the database a console there uses,
    /// every other name is read from <paramref name="others"/> (unset when none). The database is made at once, so a run whose engine is not
    /// available skips the test here rather than stopping the command (<see cref="TestFolderStates.Environment"/>).
    /// </summary>
    public static Func<string, string?> Environment(string directory, Func<string, string?>? others = null) =>
        TestFolderStates.Environment(directory, others);

    /// <summary>
    /// Runs the console's command line as <c>ConsoleCli.RunAsync</c> does, with the state variables of the directory <c>--repo</c> names
    /// (<see cref="Environment"/>), every other variable the process's; a command with no <c>--repo</c> reads the process's alone.
    /// </summary>
    public static Task<int> RunAsync(string[] args, DbDataKit.Cli.CliContext context)
    {
        var at = Array.IndexOf(args, "--repo");
        var directory = at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
        return ConsoleCli.Router(directory is null ? null : Environment(directory, System.Environment.GetEnvironmentVariable)).RunAsync(args, context);
    }

    /// <summary>Writes the <c>state:</c> section that names the console's database into <c>settings.yaml</c> in <paramref name="directory"/>, for a command or a start that reads the file.</summary>
    public static void WriteState(string directory)
    {
        System.IO.Directory.CreateDirectory(directory);
        var file = ConsoleState.SettingsFileIn(directory);
        var text = File.Exists(file) ? File.ReadAllText(file) : "";
        if (text.Length > 0 && !text.EndsWith('\n')) text += "\n";
        File.WriteAllText(file, text + TestFolderStates.For(directory).Yaml);
    }
}

/// <summary>
/// Who a test signs in as at the console. An administrator is one of the console's own accounts, each of which is a break-glass administrator; a viewer is a person the
/// identity home gives the viewer role in the console's app, as every other person reaches the console.
/// </summary>
public enum ConsoleRole { Viewer, Admin }

/// <summary>
/// The people a test signs in as, made the way the console knows them: an own account for <see cref="ConsoleRole.Admin"/> (an administrator on every server, within what the server gave the console),
/// a person from the identity home otherwise, whom the home made a viewer of the console and of every server the console has joined when the person is made. When the console's home is a
/// <see cref="Tests.TestHome"/>, the person is made there too, with the same id and roles (an own account as an administrator of the console's app, as a development instance makes its
/// administrator), so the home issues them its tokens.
/// </summary>
public static class TestPeople
{
    public static UserRecord Create(IServiceProvider services, string name, ConsoleRole role, string? email = null, bool emailVerified = false)
    {
        var home = services.GetService<IIdentityHomeCalls>() as Tests.TestHome;
        var servers = services.GetRequiredService<ConsoleInstances>().All().Select(s => s.InstanceId).ToList();
        if (role == ConsoleRole.Admin)
        {
            var own = services.GetRequiredService<IUserAccounts>().CreateUser(name, email, emailVerified);
            home?.Know(own.Id, name, email, DbDataKit.Web.Trust.ServerRole.Admin, servers, DbDataKit.Web.Trust.ServerRole.Admin);
            return own;
        }
        var roles = new Dictionary<string, IReadOnlyList<string>> { ["app:" + DbDataKit.Identity.HomeRecord.DefaultApp] = ["viewer"] };
        foreach (var server in servers)
            roles["server:" + server] = ["viewer"];
        var identity = new DbDataKit.Identity.HomeIdentity("home-" + Guid.NewGuid().ToString("N")[..16], name, email, [], roles, emailVerified);
        home?.Know(identity.UserId, name, email, DbDataKit.Web.Trust.ServerRole.Viewer, servers, DbDataKit.Web.Trust.ServerRole.Viewer);
        return services.GetRequiredService<DbDataKit.Identity.FederatedUsers>().SignIn(identity)!;
    }

    /// <summary>A session of <paramref name="user"/>: of the console's own sessions for an own account, of the sessions from the home for a person from it.</summary>
    public static string Session(IServiceProvider services, UserRecord user) => Session(services, user.Id);

    /// <summary>A session of the person <paramref name="userId"/>, made by <see cref="Create"/>.</summary>
    public static string Session(IServiceProvider services, string userId)
    {
        var federated = services.GetRequiredService<DbDataKit.Identity.FederatedUsers>();
        return federated.Get(userId) is not null
            ? federated.Start(userId, new DbDataKit.Identity.HomeGrant(null, null)).Id
            : services.GetRequiredService<ISessionStore>().Create(userId).Id;
    }

    public static string Session(IServiceProvider services, string name, ConsoleRole role) => Session(services, Create(services, name, role));
}
