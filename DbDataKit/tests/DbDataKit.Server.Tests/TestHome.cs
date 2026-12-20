using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Identity;
using DbDataKit.Operations;
using DbDataKit.State;
using DbDataKit.Web;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// An identity home in the test's process: the home's admin API (<see cref="IdentityAdminApi"/>) on a state of its own, which the console calls as it calls the Gateway that holds its home, claiming
/// the roles the console asks for. A test that registers one (<c>services.AddSingleton&lt;IIdentityHomeCalls&gt;(home)</c>) gets the people <see cref="TestPeople"/> makes at the home too, so they are
/// issued the home's tokens. <see cref="Calls"/> counts the calls, so a test can see what the console keeps.
/// </summary>
public sealed class TestHome : IIdentityHomeCalls
{
    private readonly Lazy<StateDatabase> _state;
    private readonly Lazy<IdentityAdminApi> _api;
    private readonly OperationPipeline _pipeline = new();
    private int _calls;

    public TestHome(string directory)
    {
        _state = new(() => TestFolderStates.For(directory).Open(IdentityHomeState.Modules));
        _api = new(() => new IdentityAdminApi(State, "https://home.example.invalid/identity/"));
    }

    /// <summary>The home's state: its people, assignments and tokens.</summary>
    public StateDatabase State => _state.Value;

    /// <summary>How many calls the console made.</summary>
    public int Calls => Volatile.Read(ref _calls);

    /// <summary>Whether the home answers; false makes every call fail as an unreachable server does.</summary>
    public bool Answering { get; set; } = true;

    public string? Home => "home";

    public async Task<(int Status, JsonNode? Body)> CallAsync(ServerRole roles, HttpMethod method, string path, object? body, CancellationToken ct)
    {
        Interlocked.Increment(ref _calls);
        if (!Answering) throw new HttpRequestException("The home is not answering.");
        var input = body switch { null => null, JsonNode node => node, _ => JsonSerializer.SerializeToNode(body) };
        var answer = await _api.Value.HandleAsync(method.Method, path, input, new OperationCaller("console", OperationEndpoints.RoleNames(roles), OperationConnection.Web), _pipeline, ct);
        return (answer.Status, answer.Body);
    }

    /// <summary>What a test passes as the console's <c>configure</c>: a home of its own under <paramref name="directory"/>, then <paramref name="more"/>.</summary>
    public static Action<IServiceCollection> In(string directory, Action<IServiceCollection>? more = null) => services =>
    {
        services.AddSingleton<IIdentityHomeCalls>(new TestHome(Path.Combine(directory, "test-home")));
        more?.Invoke(services);
    };

    /// <summary>
    /// A person of the home with <paramref name="consoleRoles"/> in the console's app, signed in to the console as a person of the home (what a sign-in through it records), and their id at both.
    /// </summary>
    public UserRecord Person(IServiceProvider console, string name, ServerRole consoleRoles = ServerRole.Viewer)
    {
        var user = new IdentityUserStore(State).CreateUser(name, null, emailVerified: false);
        Know(user.Id, name, null, consoleRoles, [], ServerRole.None);
        var identity = new HomeIdentity(user.Id, name, null, [], new Dictionary<string, IReadOnlyList<string>> { ["app:" + HomeRecord.DefaultApp] = ServerRoles.Names(consoleRoles) });
        return console.GetRequiredService<FederatedUsers>().SignIn(identity)!;
    }

    /// <summary>Makes the person <paramref name="id"/> at the home, with <paramref name="consoleRoles"/> in the console's app and <paramref name="serverRoles"/> on each of <paramref name="servers"/>.</summary>
    public void Know(string id, string name, string? email, ServerRole consoleRoles, IEnumerable<string> servers, ServerRole serverRoles)
    {
        new IdentityUserStore(State).UpsertFederated(id, name, email);
        var directory = new HomeDirectory(State);
        directory.AssignApp(AssignmentSubject.User(id), HomeRecord.DefaultApp, consoleRoles);
        foreach (var server in servers) directory.Assign(AssignmentSubject.User(id), server, serverRoles);
    }

    /// <summary>The person a token signs in as at a Gateway that holds this home: the check its <c>mcp</c> module and its other endpoints make of a <c>ddk_</c> token.</summary>
    public UserRecord? AtTheGateway(string token) => new AccessTokens(State, new IdentityUserStore(State)).VerifyBearer(token);
}
