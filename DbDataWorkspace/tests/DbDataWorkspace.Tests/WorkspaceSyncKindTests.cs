using System.Net;
using System.Text.Json.Nodes;

namespace DbDataWorkspace.Tests;

/// <summary>
/// The Sync project kind (plan 33 SC22a): a new project starts as a replication set in Sync's repository layout, and a draft is checked and packaged in the server's process by Sync's own packaging; no <c>dbdatasync</c> is needed.
/// </summary>
[Collection(ServerCollection.Name)]
public sealed class WorkspaceSyncKindTests
{
    private static async Task<string> DraftAsync(WorkspaceHarness server, string project = "orders-set")
    {
        var made = await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", new JsonObject { ["id"] = project, ["kind"] = "sync", ["title"] = "Orders set" }.ToJsonString());
        Assert.Equal(HttpStatusCode.Created, made.Response.StatusCode);
        return (string)(await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/{project}/drafts", """{"name":"draft"}""")).Body!["id"]!;
    }

    private static async Task<JsonNode> CheckAsync(WorkspaceHarness server, string id, string project = "orders-set") =>
        (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/{project}/drafts/{id}/projects/{project}/check")).Body!;

    private static async Task Put(WorkspaceHarness server, string id, string path, string content) =>
        Assert.True((await server.AsAda(HttpMethod.Put, $"/api/v1/workspaces/orders-set/drafts/{id}/files/{path}", new JsonObject { ["content"] = content }.ToJsonString())).Response.IsSuccessStatusCode);

    private static async Task<string> Read(WorkspaceHarness server, string id, string path) =>
        (string)(await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders-set/drafts/{id}/files/{path}")).Body!["content"]!;

    [Fact]
    public async Task A_sync_project_starts_as_a_replication_set_in_the_layout_of_a_sync_repository_with_references_and_no_secret()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);

        var files = (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders-set/drafts/{id}/files")).Body!["files"]!.AsArray().Select(f => (string)f!["path"]!).ToList();
        Assert.Contains("config/replications/orders/task.yaml", files);
        Assert.Contains("config/replications/orders/table-mappings/orders.yaml", files);
        Assert.Contains("config/connections/source-db.yaml", files);
        Assert.Contains("config/connections/target-db.yaml", files);
        Assert.Contains("password_secret: secret:dbdatakit:sync:connection:source-db", await Read(server, id, "config/connections/source-db.yaml"));
        Assert.StartsWith("schemaVersion: 2", await Read(server, id, "config/replications/orders/task.yaml"));
        Assert.Contains("Orders set", await Read(server, id, "README.md"));
        Assert.Contains("secrets/", await Read(server, id, ".gitignore"));

        var check = await CheckAsync(server, id);
        Assert.Equal("sync", (string)check["kind"]!);
        Assert.True((bool)check["ok"]!, check.ToJsonString());
    }

    [Fact]
    public async Task A_mapping_with_no_column_cache_is_refused_with_its_file_and_Syncs_words()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        var mapping = await Read(server, id, "config/replications/orders/table-mappings/orders.yaml");
        await Put(server, id, "config/replications/orders/table-mappings/orders.yaml", mapping.Replace("sourceColumns:\n- name: id\n  nativeType: bigint\n  isPrimaryKey: true\n  keyOrdinal: 1\n", "sourceColumns: []\n"));

        var check = await CheckAsync(server, id);
        Assert.False((bool)check["ok"]!);
        var finding = check["diagnostics"]!.AsArray().Single(d => (string)d!["severity"]! == "error")!;
        Assert.Equal("DBD-WS-SYNC", (string)finding["code"]!);
        Assert.Equal("config/replications/orders/table-mappings/orders.yaml", (string)finding["file"]!);      // relative to the draft, not the server's folder
        Assert.Contains("has no cached source column", (string)finding["message"]!);
        Assert.DoesNotContain("Nothing was sent", check.ToJsonString());
    }

    [Theory]
    [InlineData("  password_secret: secret:dbdatakit:sync:connection:source-db", "  password: hunter2", "holds a password value", 10)]
    [InlineData("  password_secret: secret:dbdatakit:sync:connection:source-db", "  password_secret: hunter2", "not a secret reference", 10)]
    public async Task A_connection_file_that_holds_a_password_in_place_of_a_reference_is_refused_with_its_line_whatever_the_program_says(string was, string now, string words, int line)
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        var text = await Read(server, id, "config/connections/source-db.yaml");
        await Put(server, id, "config/connections/source-db.yaml", text.Replace(was, now));

        var finding = (await CheckAsync(server, id))["diagnostics"]!.AsArray().First(d => (string)d!["code"]! == "DBD-WS-SYNC-SECRET")!;
        Assert.Equal("config/connections/source-db.yaml", (string)finding["file"]!);
        Assert.Equal(line, (int)finding["line"]!);
        Assert.Contains(words, (string)finding["message"]!);
        Assert.DoesNotContain("hunter2", (string)finding["message"]!);        // the value is not repeated
    }

    [Fact]
    public async Task A_password_in_a_connection_string_and_a_file_under_secrets_are_refused()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        await Put(server, id, "config/connections/odbc.yaml", "schema: connection/1\nname: odbc\nengine: odbc\nconnection_string: 'Driver=x;Server=s;Pwd=hunter2;'\n");
        await Put(server, id, "config/secrets/store.json", "{}");

        var findings = (await CheckAsync(server, id))["diagnostics"]!.AsArray().Where(d => (string)d!["code"]! == "DBD-WS-SYNC-SECRET").ToList();
        Assert.Contains(findings, f => (string)f!["file"]! == "config/connections/odbc.yaml" && (int)f["line"]! == 4);
        Assert.Contains(findings, f => (string)f!["file"]! == "config/secrets/");
        // a reference in the connection string is what is meant and is not refused
        await Put(server, id, "config/connections/odbc.yaml", "schema: connection/1\nname: odbc\nengine: odbc\nconnection_string: 'Driver=x;Server=s;Pwd=secret:dbdatakit:sync:connection:odbc;'\n");
        Assert.DoesNotContain(((await CheckAsync(server, id))["diagnostics"]!.AsArray()), f => (string)f!["file"]! == "config/connections/odbc.yaml");
    }

    [Fact]
    public async Task The_check_writes_nothing_in_the_draft()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        var check = await CheckAsync(server, id);
        Assert.True((bool)check["ok"]!, check.ToJsonString());
        Assert.Empty((await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders-set/drafts/{id}/changes")).Body!["changes"]!.AsArray());
    }

    /// <summary>Making the package restores the libraries of the set's built-in drivers from nuget.org for the runners' platform.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("win-x64")]
    public async Task A_package_is_made_for_the_platform_the_server_is_told_the_runners_run_on_and_for_its_own_when_it_is_not(string? platform)
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        var root = Directory.CreateTempSubdirectory("ddw-sync-platform-").FullName;
        try
        {
            foreach (var file in (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders-set/drafts/{id}/files")).Body!["files"]!.AsArray().Select(f => (string)f!["path"]!))
            {
                var path = Path.Combine(root, file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, await Read(server, id, file));
            }
            var kind = new DbDataKit.Authoring.Server.SyncProjectKind(new DbDataKit.Authoring.Server.SyncPackageSettings(platform));
            var made = await kind.ProduceAsync(root, "orders-set", Path.Combine(root, "artifact"), CancellationToken.None);
            Assert.True(made.Succeeded, made.Message);
            var index = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "artifact", "files", "repo", "driver-libraries.json")))!;
            Assert.Equal(platform ?? (OperatingSystem.IsWindows() ? "win-x64" : "linux-x64"), (string)index["Platform"]!);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>Making the package restores the libraries of the set's built-in drivers; on a server whose outbound list does not hold nuget.org, the build is refused at that restore and says why.</summary>
    [Fact]
    public async Task A_build_on_a_server_whose_outbound_list_lacks_the_package_source_is_refused_at_the_restore()
    {
        await using var server = await WorkspaceHarness.StartAsync(outbound: ["ssh://github.com"]);
        var id = await DraftAsync(server);
        var made = await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/orders-set/drafts/{id}/projects/orders-set/builds");
        Assert.Equal(HttpStatusCode.Accepted, made.Response.StatusCode);
        var build = (string)made.Body!["id"]!;
        JsonNode detail = null!;
        for (var i = 0; i < 600; i++)
        {
            detail = (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders-set/drafts/{id}/projects/orders-set/builds/{build}")).Body!;
            if ((string)detail["build"]!["status"]! is "succeeded" or "failed") break;
            await Task.Delay(100);
        }
        Assert.Equal("failed", (string)detail["build"]!["status"]!);
        Assert.Contains(DbDataKit.Outbound.OutboundReasons.NuGetRestoreOperation, detail.ToJsonString());
        Assert.Contains(server.Audit(), e => e.Command == DbDataWorkspace.Server.WorkspaceOutbound.AuditCommand && e.Outcome == "refused: " + DbDataKit.Outbound.OutboundReasons.NuGetRestoreOperation);
    }
}
