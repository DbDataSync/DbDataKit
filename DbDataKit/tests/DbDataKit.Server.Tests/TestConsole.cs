using System.Security.Cryptography.X509Certificates;
using DbDataKit.State;
using DbDataKit.Testing.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

[assembly: AssemblyFixture(typeof(TestFolderStates))]

namespace DbDataKit.Server;   // the parent namespace of both console test projects, which compile this one file

/// <summary>
/// The console and the Workspace as the tests build them: on a state of the test's own on the run's engine (<see cref="TestFolderStates"/>, one database
/// per directory while the directory is used) when the test's settings name none, so a console started again on its directory, and a command run on it, find
/// what it wrote. A test that names a state keeps it.
/// </summary>
public static class TestConsole
{
    /// <summary>The key id of the publisher key the console's signer signs versions with, which the policy the console pushes names.</summary>
    public static async Task<string> PublisherKeyIdAsync(WebApplication console) =>
        (await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<ConsoleSuiteTrust>(console.Services).Signer.StatusAsync(default)).Publisher
            ?? throw new InvalidOperationException("The console's signer names no publisher key.");

    public static WebApplication Build(ConsoleSettings settings, X509Certificate2 certificate, Action<string> log, string? webRoot = null, Action<IServiceCollection>? configure = null) =>
        ConsoleHost.Build(settings.State is null ? settings with { State = TestFolderStates.For(settings.Directory).Settings } : settings, certificate, log, webRoot, configure);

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

/// <summary>
/// A server joined to a console in a test as a join token joins it: the console issues it a suite certificate of its kind and group, with the most the
/// console may grant on it, lists it, and publishes the policy to it.
/// </summary>
public static class TestJoins
{
    /// <param name="product">The console's word for the server's program, when it is not its kind's name (an ODBC proxy's <c>proxy-x32</c>).</param>
    /// <param name="listeners">The listeners the server's join tells the console of (an ODBC proxy's Flight listener); null for none.</param>
    public static async Task<DbDataKit.Web.Trust.RegisteredInstance> JoinAsync(WebApplication console, DbDataKit.Trust.SuiteTrustFolder folder, Uri url, string id, string kind, string? group,
        DbDataKit.Web.Trust.ServerRole ceiling, string? name = null, string? product = null, IReadOnlyDictionary<string, string[]>? listeners = null)
    {
        var closed = DbDataKit.Web.Trust.ServerRoles.Close(ceiling);
        await IssueAsync(console, folder, url.IdnHost, id, kind, group, closed);
        // a Gateway, a Runner and a Workspace join as their kind's name
        var registered = console.Services.GetRequiredService<DbDataKit.Web.Trust.InstanceRegistry>().Add(
            new DbDataKit.Web.Trust.JoinedServer(id, name ?? id, product ?? kind, url, "", [], closed, group, "test", "test", DateTimeOffset.UtcNow) { Listeners = listeners, TrustDomain = DbDataKit.Trust.LocalSuiteIssuer.TestDomain });
        await PublishToAsync(console, folder);
        return registered;
    }

    /// <summary>
    /// Issues a suite certificate of <paramref name="kind"/>, <paramref name="group"/> and <paramref name="id"/> into <paramref name="folder"/> and keeps the published policy there, without
    /// listing a server: a caller such as a Runner group's instance that only calls other peers.
    /// </summary>
    public static async Task IssueAsync(WebApplication console, DbDataKit.Trust.SuiteTrustFolder folder, string host, string id, string kind, string? group,
        DbDataKit.Web.Trust.ServerRole ceiling = DbDataKit.Web.Trust.ServerRole.Viewer)
    {
        var key = DbDataKit.Trust.SuiteCredential.NewKey();
        var issued = await IssueByTokenAsync(console.Services.GetRequiredService<ConsoleJoins>(), console.Services.GetRequiredService<ConsoleSuiteTrust>(), key, host, id, kind, group, ceiling);
        await folder.KeepIssuedAsync(key, issued, "from the join", new Uri(console.Urls.First()), default);
        await PublishToAsync(console, folder);
    }

    /// <summary>
    /// A certificate for <paramref name="key"/> as a join gets it: a token made for the kind, group and ceiling (and recorded with the signer), a join
    /// request signed with the token over the suite's root, and the signer's certificate for it.
    /// </summary>
    public static async Task<DbDataKit.Trust.SuiteIssued> IssueByTokenAsync(ConsoleJoins joins, ConsoleSuiteTrust trust, System.Security.Cryptography.ECDsa key, string host, string id,
        string kind, string? group, DbDataKit.Web.Trust.ServerRole ceiling = DbDataKit.Web.Trust.ServerRole.Viewer, CancellationToken ct = default)
    {
        var product = kind == DbDataKit.Trust.SuiteKinds.Proxy ? DbDataKit.Hosting.Startup.SuiteServices.OdbcProxy64.DataFolder : kind;
        var closed = DbDataKit.Web.Trust.ServerRoles.Close(ceiling);
        var minted = await joins.MintAsync(new DbDataKit.Web.Trust.JoinScope(product, closed, group), "test", "Test", audited: false, ct: ct);
        var request = Convert.ToBase64String(DbDataKit.Trust.SuiteCredential.Request(key));
        var join = new DbDataKit.Web.Trust.JoinRequest("j-" + Guid.NewGuid().ToString("N")[..12], minted.Record.Verifier, null, product, group, id, id, $"https://{host}:7822",
            new string('a', 64), System.Buffers.Text.Base64Url.EncodeToString(new byte[32]), CertificateRequest: request);
        var proof = DbDataKit.Web.Trust.JoinTokens.KeyFor(minted.Token)!.Sign(DbDataKit.Web.Trust.JoinProof.Request(trust.RootFingerprint, join));
        join = join with { Proof = System.Buffers.Text.Base64Url.EncodeToString(proof) };
        return await trust.IssueAsync(new DbDataKit.Trust.SuiteJoinClaim(DbDataKit.Trust.SuiteName.Of(DbDataKit.Trust.LocalSuiteIssuer.TestDomain, kind, group ?? DbDataKit.Trust.SuiteKinds.DefaultGroup(kind), id), [host],
            DbDataKit.Web.Trust.ServerRoles.Names(closed), Convert.FromBase64String(request), DbDataKit.Trust.SuiteJoinClaim.ServerJoin,
            System.Text.Json.JsonSerializer.Serialize(join, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))), ct);
    }

    /// <summary>Publishes the console's policy now and keeps it in <paramref name="folder"/>, as the console's push does.</summary>
    public static async Task PublishToAsync(WebApplication console, DbDataKit.Trust.SuiteTrustFolder folder) =>
        folder.KeepPolicy(await console.Services.GetRequiredService<ConsoleSuiteTrust>().PublishAsync(null, default), "pushed");

    /// <summary>Lists a server in the console's registry without issuing it a certificate: a server the console knows of, which a call cannot reach.</summary>
    public static DbDataKit.Web.Trust.RegisteredInstance Listed(DbDataKit.Web.Trust.InstanceRegistry registry, Uri url, string id, string name, string kind, DbDataKit.Web.Trust.ServerRole ceiling, string? group = "main") =>
        registry.Add(new DbDataKit.Web.Trust.JoinedServer(id, name, kind, url, "", [], DbDataKit.Web.Trust.ServerRoles.Close(ceiling), group, "test", "test", DateTimeOffset.UtcNow) { TrustDomain = DbDataKit.Trust.LocalSuiteIssuer.TestDomain });

    /// <summary>Joins a server built in this process (a Workspace, a Runner): its trust folder is the one it serves with.</summary>
    public static Task<DbDataKit.Web.Trust.RegisteredInstance> JoinAsync(WebApplication console, WebApplication server, string id, string kind, DbDataKit.Web.Trust.ServerRole ceiling,
        string? name = null, string? group = null) =>
        JoinAsync(console, server.Services.GetRequiredService<DbDataKit.Web.Trust.SuiteTrustService>().Folder,
            new Uri(new Uri(server.Urls.First()).GetLeftPart(UriPartial.Authority).Replace("localhost", "127.0.0.1", StringComparison.Ordinal)), id, kind, group, ceiling, name);

    /// <summary>Joins a Workspace server built in this process on <paramref name="directory"/>.</summary>
    public static Task<DbDataKit.Web.Trust.RegisteredInstance> WorkspaceAsync(WebApplication console, WebApplication workspace, string directory, DbDataKit.Web.Trust.ServerRole ceiling, string? name = null) =>
        JoinAsync(console, workspace, DbDataWorkspace.Server.WorkspaceServer.InstanceId(directory, TestFolderStates.For(directory).Settings), DbDataKit.Trust.SuiteKinds.Workspace, ceiling, name);
}

/// <summary>
/// A link to a joined server that sends any of its management calls straight to it, as the console does for a person (the console's suite certificate on
/// the connection, the console's token for <paramref name="person"/> with <paramref name="roles"/> on each call), without the relay's table: for the calls
/// a product makes of a Runner that no screen makes (a work item for a drain that is up, one checkpoint, a step and its payload). Paths are relative to <c>/api/v1/</c>.
/// </summary>
public sealed class TestServerLink(WebApplication console, DbDataKit.Web.Trust.RegisteredInstance instance, string person, DbDataKit.Web.Trust.ServerRole roles) : DbDataKit.State.IDefinitionsLink
{
    private HttpClient? http;

    public string Name => instance.Name;

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken ct)
    {
        http ??= new HttpClient(await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<DbDataKit.Server.ConsoleInstances>(console.Services).HandlerAsync(instance, ct: ct));
        var identity = await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<DbDataKit.Server.IConsoleKeys>(console.Services).IdentityAsync(ct);
        using var request = new HttpRequestMessage(method, new Uri(instance.Url, "api/v1/" + path)) { Content = content };
        request.Headers.TryAddWithoutValidation(DbDataKit.Web.Trust.ManagementAuthentication.TokenHeader, identity.Issuer().Issue(new DbDataKit.Web.Trust.ConsoleTokenRequest(instance.InstanceId, person, person, roles)));
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }
}
