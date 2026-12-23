using DbDataGateway.Tests.Support;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DbDataKit.Config.Git;
using DbDataKit.Web.Trust;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataGateway.Tests.Config;

/// <summary>
/// The Gateway's data sources as operations, as the console calls them for a person (<c>POST /api/v1/operations/data-source/{verb}</c> with a token that names the person): the same code as the
/// management API's route, so an administrator's write is validated, committed as the person and audited, a file that would make the configuration invalid is refused with its reasons, and the
/// decision point refuses a viewer, naming the role.
/// </summary>
public sealed partial class ManagementTests
{
    private async Task<(HttpStatusCode Status, JsonNode? Body)> OperationAsync(AdmittedGateway server, string noun, string verb, ServerRole roles, object input)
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
        Assert.Equal(("Add data source scratch", "Ada"), (ConfigRecords.History(ConfigDirectory, "connections", 1)[0].Message, ConfigRecords.History(ConfigDirectory, "connections", 1)[0].AuthorName));

        var (_, list) = await OperationAsync(server, "data-source", "list", ServerRole.Admin, new { });
        Assert.Contains(list!["data_sources"]!.AsArray(), d => (string)d!["name"]! == "scratch" && (string)d["engine"]! == EngineNames.DuckDb && (bool)d["valid"]!);
        var (_, shown) = await OperationAsync(server, "data-source", "show", ServerRole.Admin, new { name = "scratch" });
        Assert.Equal(Scratch("scratch"), (string)shown!["text"]!);
        var version = (string)shown["version"]!;

        // a test connects once and reads no row; a viewer may not test
        Assert.Equal(HttpStatusCode.Forbidden, (await OperationAsync(server, "data-source", "test", ServerRole.Viewer, new { name = "scratch" })).Status);
        var (tested, test) = await OperationAsync(server, "data-source", "test", ServerRole.Admin, new { name = "scratch" });
        Assert.True(tested == HttpStatusCode.OK && (bool)test!["ok"]!, $"{tested} {test}");

        // a file that would make the configuration invalid fails with the validator's reasons as its diagnostics, each with its line, and the file stays as it was
        var invalidText = Conn.Yaml("scratch", gateway: ["batch_size: 0"]);
        var (invalid, reasons) = await OperationAsync(server, "data-source", "write", ServerRole.Admin, new { name = "scratch", text = invalidText, expected_version = version });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid);
        Assert.Equal("The data source is not valid, so nothing was written.", (string)reasons!["error"]!);
        var reason = Assert.Single(reasons["diagnostics"]!.AsArray(), d => (string?)d!["severity"] == "error")!;
        Assert.Equal(invalidText.Split('\n').ToList().FindIndex(l => l.Contains("batch_size", StringComparison.Ordinal)) + 1, (int)reason["line"]!);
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
        Assert.Contains(audit, a => (string?)a["command"] == "data-source.write" && (string?)a["target"] == "scratch" && (string?)a["outcome"] == "failed: The data source is not valid, so nothing was written.");
    }

    [Fact]
    public async Task An_administrator_publishes_a_semantic_model_and_an_app_through_the_operations_reads_a_schema_and_the_lineage_and_a_viewer_may_not_publish()
    {
        await StartAsync();
        var server = await PairAsync();
        Assert.Equal(HttpStatusCode.OK, (await OperationAsync(server, "data-source", "write", ServerRole.Admin, new { name = "sales-ro", text = SalesData("sales-ro") })).Status);

        // a model's catalog and its sources' data sources: refused to a viewer by the decision point, checked and published for an administrator
        var model = new { name = "sales_catalog", catalog = CatalogText, sources = new Dictionary<string, string> { ["sqlserver_sales"] = "sales-ro" } };
        var (refused, why) = await OperationAsync(server, "semantic-model", "publish", ServerRole.Viewer, model);
        Assert.Equal(HttpStatusCode.Forbidden, refused);
        Assert.Contains("'semantic-model publish' needs the role 'admin'", Regex.Unescape(why!.ToJsonString()));
        var (published, version) = await OperationAsync(server, "semantic-model", "publish", ServerRole.Admin, model);
        Assert.True(published == HttpStatusCode.OK, $"{published} {version}");
        Assert.Equal((1, true), ((int)version!["version"]!, (bool)version["created"]!));
        var (_, definitions) = await OperationAsync(server, "semantic-model", "definitions", ServerRole.Admin, new { });
        Assert.Contains(definitions!["models"]!.AsArray(), m => (string)m!["name"]! == "sales_catalog" && (int)m["current_version"]! == 1);
        var (_, definition) = await OperationAsync(server, "semantic-model", "definition", ServerRole.Admin, new { name = "sales_catalog" });
        Assert.Equal("sales-ro", (string)definition!["sources"]!.AsArray().Single(s => (string)s!["source"]! == "sqlserver_sales")!["data_source"]!);

        // an app: published by an administrator, listed for a viewer
        var files = new Dictionary<string, string> { ["index.html"] = Convert.ToBase64String("<p>notes</p>"u8.ToArray()) };
        var app = new { name = "notes", manifest = "schemaVersion: 1\nname: notes\nversion: 1.0.0\nentry: index.html\nroles: [viewer]\n", files };
        Assert.Equal(HttpStatusCode.Forbidden, (await OperationAsync(server, "app", "publish", ServerRole.Viewer, app)).Status);
        var (appPublished, appVersion) = await OperationAsync(server, "app", "publish", ServerRole.Admin, app);
        Assert.True(appPublished == HttpStatusCode.OK, $"{appPublished} {appVersion}");
        var (_, apps) = await OperationAsync(server, "app", "list", ServerRole.Viewer, new { });
        Assert.Contains(apps!["apps"]!.AsArray(), a => (string)a!["name"]! == "notes" && (int)a["version"]! == (int)appVersion!["version"]!);

        // a data source's schema is its tables and columns, read with the Gateway's login; the lineage names the model's data source; the mask key's value is never given
        var (read, schema) = await OperationAsync(server, "data-source", "schema", ServerRole.Admin, new { name = "sales-ro" });
        Assert.True(read == HttpStatusCode.OK, $"{read} {schema}");
        Assert.NotEmpty(schema!["tables"]!.AsArray());
        var (shown, lineage) = await OperationAsync(server, "lineage", "show", ServerRole.Viewer, new { });
        Assert.True(shown == HttpStatusCode.OK, $"{shown} {lineage}");
        Assert.NotEmpty(lineage!["nodes"]!.AsArray());
        var (_, key) = await OperationAsync(server, "mask-key", "show", ServerRole.Admin, new { });
        Assert.Equal(["exists"], key!.AsObject().Select(p => p.Key));

        // removed through the operation, the model is no longer published; each call is audited as the person's
        Assert.Equal(HttpStatusCode.OK, (await OperationAsync(server, "semantic-model", "remove", ServerRole.Admin, new { name = "sales_catalog" })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await OperationAsync(server, "semantic-model", "definition", ServerRole.Admin, new { name = "sales_catalog" })).Status);
        var audit = ConfigTestSupport.AuditEntries(dataDirectory);
        Assert.Contains(audit, a => (string?)a["command"] == "semantic-model.publish" && (string?)a["outcome"] == "ok" && (string?)a["userId"] == "ada");
        Assert.Contains(audit, a => (string?)a["command"] == "app.publish" && ((string?)a["outcome"])?.StartsWith("role:", StringComparison.Ordinal) == true);
    }
}
