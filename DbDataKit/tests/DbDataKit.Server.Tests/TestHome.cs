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
/// the roles the console asks for. <see cref="Calls"/> counts the calls, so a test can see what the console keeps.
/// </summary>
public sealed class TestHome : IIdentityHomeCalls
{
    private readonly IdentityAdminApi _api;
    private readonly OperationPipeline _pipeline = new();
    private int _calls;

    public TestHome(string directory)
    {
        State = TestFolderStates.For(directory).Open(IdentityHomeState.Modules);
        _api = new IdentityAdminApi(State, "https://home.example.invalid/identity/");
    }

    /// <summary>The home's state: its people, assignments and tokens.</summary>
    public StateDatabase State { get; }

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
        var answer = await _api.HandleAsync(method.Method, path, input, new OperationCaller("console", OperationEndpoints.RoleNames(roles), OperationConnection.Web), _pipeline, ct);
        return (answer.Status, answer.Body);
    }

    /// <summary>
    /// A person of the home with <paramref name="consoleRoles"/> in the console's app, signed in to the console as a person of the home (what a sign-in through it records), and their id at both.
    /// </summary>
    public UserRecord Person(IServiceProvider console, string name, ServerRole consoleRoles = ServerRole.Viewer)
    {
        var user = new IdentityUserStore(State).CreateUser(name, null, emailVerified: false);
        new HomeDirectory(State).AssignApp(AssignmentSubject.User(user.Id), HomeRecord.DefaultApp, consoleRoles);
        var identity = new HomeIdentity(user.Id, name, null, [], new Dictionary<string, IReadOnlyList<string>> { ["app:" + HomeRecord.DefaultApp] = ServerRoles.Names(consoleRoles) });
        return console.GetRequiredService<FederatedUsers>().SignIn(identity)!;
    }

    /// <summary>The person a token signs in as at a Gateway that holds this home: the check its <c>mcp</c> module and its other endpoints make of a <c>ddk_</c> token.</summary>
    public UserRecord? AtTheGateway(string token) => new AccessTokens(State, new IdentityUserStore(State)).VerifyBearer(token);
}
