using DbDataKit.Server;
using DbDataKit.Cli;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server.Tests;

/// <summary>The console's <c>instance</c> verbs (plan 13, T04, T07 and U12) against a real pairing exchange.</summary>
public sealed class ConsoleInstanceCliTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-console-cli-" + Guid.NewGuid().ToString("N")[..8]);
    private PairableServer server = null!;

    public async ValueTask InitializeAsync() => server = await PairableServer.StartAsync();

    public async ValueTask DisposeAsync()
    {
        await server.DisposeAsync();
        TestFolders.Delete(directory);
    }

    private async Task<(int Exit, string Out, string Err, IDictionary<string, object?> Data)> Run(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var context = new CliContext(o, e, TextReader.Null);
        var exit = await TestConsole.RunAsync([.. args, "--repo", directory], context);
        return (exit, o.ToString(), e.ToString(), context.Data);
    }

    /// <summary>Joins the server to the console of this directory, which runs only for the join, as a join token does.</summary>
    private async Task JoinAsync(string name)
    {
        var console = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"));
        await console.StartAsync();
        try { await server.JoinAsync(console, ServerRole.Viewer, name); }
        finally { await console.StopAsync(); await console.DisposeAsync(); }
    }

    [Fact]
    public async Task A_joined_server_is_listed_and_forgotten_from_the_command_line_and_forgetting_revokes_its_certificates()
    {
        var empty = await Run("instance", "list");
        Assert.Equal(0, empty.Exit);
        Assert.Contains("No server has joined", empty.Out);

        await JoinAsync("build-1");
        var listed = await Run("instance", "list");
        Assert.Contains("build-1", listed.Out);
        Assert.True(listed.Out.Contains("fake-server 9.9.9  ready"), listed.Out);
        var row = Assert.Single((IEnumerable<Dictionary<string, object?>>)listed.Data["instances"]!);
        Assert.Equal(true, row["reachable"]);
        Assert.Equal($"spiffe://{server.Trust.TrustDomain()}/workspace/{PairableServer.InstanceId}", row["peer"]);

        var offline = await Run("instance", "list", "--offline");
        Assert.DoesNotContain("ready", offline.Out);

        var removed = await Run("instance", "remove", "build-1");
        Assert.Equal(0, removed.Exit);
        Assert.Contains("revoked its suite certificates", removed.Out);
        Assert.Equal(1, (await Run("instance", "remove", "build-1")).Exit);
        Assert.Contains("No server has joined", (await Run("instance", "list")).Out);
        Assert.Contains("1 of them revoked", (await Run("trust", "status")).Out);
    }

    [Theory]
    [InlineData("add")]
    [InlineData("rotate-key")]
    [InlineData("pending")]
    [InlineData("confirm")]
    [InlineData("reject")]
    public async Task The_verbs_of_pairing_are_gone(string verb)
    {
        var said = await Run("instance", verb, server.Url.AbsoluteUri);
        Assert.Equal(2, said.Exit);
        Assert.Contains(verb, said.Err);
    }
}
