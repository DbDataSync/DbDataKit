using System.Text.Json.Nodes;
using DbDataKit.Config.Git;
using DbDataKit.Operations;
using DbDataKit.Outbound;
using DbDataKit.Web.Trust;

namespace DbDataKit.Web.Tests;

/// <summary>A service's outbound list as operations over a file that holds the list alone: shown, checked and stored, a cut-off refused until confirmed, an entry that is not valid refused naming it.</summary>
public sealed class OutboundOperationsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ddk-outbound-ops").FullName;
    private readonly List<(string Path, string Message, GitAuthor Author)> _recorded = [];
    private static readonly OperationCaller Ana = OperationCaller.Of("ana", ["admin"], OperationConnection.Web);
    private static readonly OperationCaller Bo = OperationCaller.Of("bo", ["viewer"], OperationConnection.Web);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private (OutboundOperations Operations, OutboundGate Gate, GroupOutboundList Store) Open(Func<OutboundList, IReadOnlyList<OutboundConnectionProblem>>? connections = null)
    {
        var store = new GroupOutboundList(new GroupConfigFile(_folder, OutboundListFile.Console.FileName, OutboundListFile.Console.Format, OutboundListFile.Keys,
            (path, message, author) => _recorded.Add((path, message, author)), OutboundListFile.Console.Check));
        var gate = new OutboundGate(GroupOutboundList.Read(store.Text()), "console");
        var operations = new OutboundOperations(gate, new OutboundOperationsOptions
        {
            Server = "the console",
            Save = (caller, entries) => store.Save(entries, new GitAuthor(caller.Person, $"{caller.Person}@console.invalid")),
            Connections = connections,
        });
        return (operations, gate, store);
    }

    private static JsonObject Entries(bool confirm = false, params string[] entries) => new() { ["entries"] = new JsonArray([.. entries.Select(e => (JsonNode?)e)]), ["confirm"] = confirm };

    [Fact]
    public async Task A_list_is_stored_in_its_file_recorded_in_the_callers_name_and_used_at_once()
    {
        var (operations, gate, store) = Open();
        gate.Add(OutboundReasons.ManagedServer, new OutboundDestination("runner", 7840));
        var pipeline = new OperationPipeline();

        var set = await pipeline.InvokeAsync(operations.Set, Ana, Entries(false, "https://api.openai.com"));

        Assert.True(set.Ok, set.Error?.Message);
        Assert.Equal(["https://api.openai.com"], store.Load().Entries);
        Assert.StartsWith("schema: console-outbound/1", File.ReadAllText(Path.Combine(_folder, "outbound.yml")));
        var (path, _, author) = Assert.Single(_recorded);
        Assert.Equal(Path.Combine(_folder, "outbound.yml"), path);
        Assert.Equal("ana", author.Name);
        gate.Check("model.call", "api.openai.com", 443);
        Assert.Throws<OutboundRefusedException>(() => gate.Check("model.call", "api.example.com", 443));

        var shown = await pipeline.InvokeAsync(operations.Show, Bo, new JsonObject());
        Assert.True(shown.Ok, shown.Error?.Message);
        var additions = shown.Output!["additions"]!.AsArray();
        Assert.Equal("runner:7840", Assert.Single(additions)!["destination"]!.GetValue<string>());
        Assert.Equal(OutboundReasons.ManagedServer, additions[0]!["reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_viewer_cannot_store_a_list_and_an_entry_that_is_not_valid_is_refused_naming_it()
    {
        var (operations, _, store) = Open();
        var pipeline = new OperationPipeline();

        var viewer = await pipeline.InvokeAsync(operations.Set, Bo, Entries(false, "https://api.openai.com"));
        Assert.Equal(OperationErrorKinds.Role, viewer.Error!.Kind);

        var wrong = await pipeline.InvokeAsync(operations.Set, Ana, Entries(false, "ftp://files.example"));
        Assert.Equal(OperationErrorKinds.Failed, wrong.Error!.Kind);
        Assert.Contains("ftp://files.example", wrong.Error.Message);
        Assert.False(store.Load().Restricted);
        Assert.Empty(_recorded);
    }

    [Fact]
    public async Task A_list_that_cuts_off_a_connection_is_refused_naming_it_until_confirmed()
    {
        var (operations, _, store) = Open(list => list.Allows(new OutboundDestination("db.example", 5432)) ? [] : [new OutboundConnectionProblem("sales", "db.example:5432", "not on the list")]);
        var pipeline = new OperationPipeline();

        var check = await pipeline.InvokeAsync(operations.Check, Ana, new JsonObject { ["entries"] = new JsonArray("https://api.openai.com") });
        Assert.True(check.Ok, check.Error?.Message);
        Assert.Equal("sales", Assert.Single(check.Output!["cut_off"]!.AsArray())!["connection"]!.GetValue<string>());

        var refused = await pipeline.InvokeAsync(operations.Set, Ana, Entries(false, "https://api.openai.com"));
        Assert.Equal(OperationFailures.Conflict, refused.Error!.Reason);
        Assert.Contains("sales", refused.Error.Message);
        Assert.False(store.Load().Restricted);

        var confirmed = await pipeline.InvokeAsync(operations.Set, Ana, Entries(true, "https://api.openai.com"));
        Assert.True(confirmed.Ok, confirmed.Error?.Message);
        Assert.Equal(["https://api.openai.com"], store.Load().Entries);
    }

    [Theory]
    [InlineData("schema: gateway-outbound/1\noutbound:\n  - https://login.example.com\n", null)]
    [InlineData("outbound:\n  - https://login.example.com\n", "schema")]
    [InlineData("schema: gateway-outbound/1\noutbound:\n  - ftp://x.example\n", "ftp://x.example")]
    [InlineData("schema: gateway-outbound/1\nrefresh_seconds: 5\n", "refresh_seconds")]
    public void A_list_file_is_read_strictly_naming_the_file_and_what_is_wrong(string text, string? names)
    {
        var problem = OutboundListFile.Gateway.Check(text, "gateway/outbound.yaml");
        if (names is null) Assert.Null(problem);
        else
        {
            Assert.NotNull(problem);
            Assert.Contains("gateway/outbound.yaml", problem);
            Assert.Contains(names, problem);
        }
    }
}
