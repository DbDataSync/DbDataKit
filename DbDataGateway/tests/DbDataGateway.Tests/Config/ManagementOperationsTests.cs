using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DbDataKit.Config.Git;
using DbDataKit.Web.Trust;

namespace DbDataGateway.Tests.Config;

/// <summary>
/// The Gateway's data sources as operations, as the console calls them for a person (<c>POST /api/v1/operations/data-source/{verb}</c> with a token that names the person): the same code as the
/// management API's route, so an administrator's write is validated, committed as the person and audited, a file that would make the configuration invalid is refused with its reasons, and the
/// decision point refuses a viewer, naming the role.
/// </summary>
public sealed partial class ManagementTests
{
    private async Task<(HttpStatusCode Status, JsonNode? Body)> OperationAsync(PairedServer server, string noun, string verb, ServerRole roles, object input)
    {
        var answer = await CallAsync(server, HttpMethod.Post, $"/api/v1/operations/{noun}/{verb}", roles, JsonSerializer(input));
        var text = await answer.Content.ReadAsStringAsync();
        return (answer.StatusCode, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    [Fact]
    public async Task An_administrator_adds_shows_and_removes_a_data_source_through_the_operations_and_a_viewer_is_refused()
    {
        await StartAsync();
        var server = await PairAsync();

        var listing = JsonNode.Parse(await (await CallAsync(server, HttpMethod.Get, "/api/v1/operations", ServerRole.Viewer)).Content.ReadAsStringAsync())!;
        var names = listing["operations"]!.AsArray().Select(o => $"{o!["noun"]} {o["verb"]}").ToList();
        Assert.Contains("data-source write", names);
        Assert.Contains("data-source remove", names);

        // a viewer is refused by the decision point, naming the role, and nothing is written
        var (refused, why) = await OperationAsync(server, "data-source", "write", ServerRole.Viewer, new { name = "scratch", text = Scratch("scratch") });
        Assert.Equal(HttpStatusCode.Forbidden, refused);
        Assert.Contains("'data-source write' needs the role 'admin'", Regex.Unescape(why!.ToJsonString()));
        Assert.False(File.Exists(Path.Combine(ConfigDirectory, "connections", "scratch.yaml")));

        // an administrator adds one: the file, served at once, a commit by the person
        var (written, done) = await OperationAsync(server, "data-source", "write", ServerRole.Admin, new { name = "scratch", text = Scratch("scratch") });
        Assert.True(written == HttpStatusCode.OK, $"{written} {done}");
        Assert.True((bool)done!["created"]!);
        Assert.Equal(Scratch("scratch"), File.ReadAllText(Path.Combine(ConfigDirectory, "connections", "scratch.yaml")));
        Assert.True(Options.CurrentValue.DataSources.ContainsKey("scratch"));
        Assert.Equal(("Add data source scratch", "Ada"), (new GitCommitService(ConfigDirectory).GetHistory("connections", 1)[0].Message, new GitCommitService(ConfigDirectory).GetHistory("connections", 1)[0].AuthorName));

        var (_, list) = await OperationAsync(server, "data-source", "list", ServerRole.Admin, new { });
        Assert.Contains(list!["data_sources"]!.AsArray(), d => (string)d!["name"]! == "scratch" && (string)d["engine"]! == "duckdb" && (bool)d["valid"]!);
        var (_, shown) = await OperationAsync(server, "data-source", "show", ServerRole.Admin, new { name = "scratch" });
        Assert.Equal(Scratch("scratch"), (string)shown!["text"]!);
        var version = (string)shown["version"]!;

        // a test connects once and reads no row; a viewer may not test
        Assert.Equal(HttpStatusCode.Forbidden, (await OperationAsync(server, "data-source", "test", ServerRole.Viewer, new { name = "scratch" })).Status);
        var (tested, test) = await OperationAsync(server, "data-source", "test", ServerRole.Admin, new { name = "scratch" });
        Assert.True(tested == HttpStatusCode.OK && (bool)test!["ok"]!, $"{tested} {test}");

        // a file that would make the configuration invalid is refused with the validator's reasons, and the file stays as it was
        var (invalid, reasons) = await OperationAsync(server, "data-source", "write", ServerRole.Admin, new { name = "scratch", text = Conn.Yaml("scratch", gateway: ["batch_size: 0"]), expected_version = version });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid);
        Assert.Contains("nothing was written", reasons!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(Scratch("scratch"), File.ReadAllText(Path.Combine(ConfigDirectory, "connections", "scratch.yaml")));

        // a removal that names an old version is refused; one that names the version read removes it
        Assert.Equal(HttpStatusCode.Conflict, (await OperationAsync(server, "data-source", "remove", ServerRole.Admin, new { name = "scratch", expected_version = "0000" })).Status);
        var (removed, gone) = await OperationAsync(server, "data-source", "remove", ServerRole.Admin, new { name = "scratch", expected_version = version });
        Assert.True(removed == HttpStatusCode.OK, $"{removed} {gone}");
        Assert.False(File.Exists(Path.Combine(ConfigDirectory, "connections", "scratch.yaml")));
        Assert.Equal(HttpStatusCode.NotFound, (await OperationAsync(server, "data-source", "show", ServerRole.Admin, new { name = "scratch" })).Status);

        // the data sources' own audit has the write and the removal as the person's, as on the route; the operations' calls are recorded beside them
        var audit = ConfigTestSupport.AuditEntries(dataDirectory);
        Assert.Contains(audit, a => (string?)a["command"] == "data-source write" && (string?)a["outcome"] == "created" && (string?)a["userId"] == "ada");
        Assert.Contains(audit, a => (string?)a["command"] == "data-source delete" && (string?)a["outcome"] == "removed");
        Assert.Contains(audit, a => (string?)a["command"] == "data-source.write" && ((string?)a["outcome"])?.StartsWith("role: 'data-source write' needs the role 'admin'", StringComparison.Ordinal) == true);
    }
}
