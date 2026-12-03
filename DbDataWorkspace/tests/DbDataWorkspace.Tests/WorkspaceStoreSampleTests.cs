using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Authoring.Server;

namespace DbDataWorkspace.Tests;

/// <summary>
/// The sample rows of a store draft per entity: the route runs <c>dbdatastore project sample</c> on a copy of the draft with the seed, scale and limit asked for, and answers the program's entities, or its words when it
/// stops. These run a stand-in <c>dbdatastore</c> (a shell script) for the mechanics; what the real command makes of a folder of models is <c>DbDataStore.Tests</c>' <c>StoreSampleCommandTests</c>.
/// </summary>
[Collection(ServerCollection.Name)]
public sealed class WorkspaceStoreSampleTests
{
    /// <summary>
    /// A stand-in that records its arguments and folder, and answers as <c>dbdatastore project sample --format json</c> does: one entity whose first value is the seed it was given, or, when the draft has
    /// <c>samples/broken.txt</c>, exit 1 with the program's refusal in <c>errors</c>.
    /// </summary>
    private static string Fake()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("the stand-in dbdatastore is a shell script");
            return "";
        }
        var folder = Directory.CreateTempSubdirectory("ddw-fake-store-").FullName;
        var path = Path.Combine(folder, "dbdatastore");
        var script = """
            #!/bin/bash
            echo "$@" > "$(dirname "$0")/arguments.txt"
            pwd > "$(dirname "$0")/folder.txt"
            seed=1; while [ $# -gt 0 ]; do case "$1" in --seed) seed="$2"; shift;; esac; shift; done
            if [ -e samples/broken.txt ]; then
              echo '{"schema":"dbdatastore.output/1","command":"project sample","exit_code":1,"ok":false,"data":{"seed":1,"scale":100,"entities":[]},"messages":[],"errors":["samples/mdm/territory.yaml, line 3: the row has 1 value, and the table has 2 columns."]}'
              exit 1
            fi
            echo "{\"schema\":\"dbdatastore.output/1\",\"command\":\"project sample\",\"exit_code\":0,\"ok\":true,\"data\":{\"seed\":$seed,\"scale\":20,\"entities\":[{\"table\":\"mdm.territory\",\"file\":null,\"count\":20,\"columns\":[{\"name\":\"code\",\"type\":\"VARCHAR\",\"nullable\":false}],\"rows\":[[\"s$seed\"]]}]},\"messages\":[],\"errors\":[]}"
            """;
        File.WriteAllText(path, script.ReplaceLineEndings("\n") + "\n", new UTF8Encoding(false));
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private static async Task<string> DraftAsync(WorkspaceHarness server)
    {
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/projects", """{"id":"mdm","kind":"store"}""")).Response.StatusCode);
        return (string)(await server.AsAda(HttpMethod.Post, "/api/v1/projects/mdm/workspaces", """{"name":"draft"}""")).Body!["id"]!;
    }

    private static Task<(HttpResponseMessage Response, JsonNode? Body)> Sample(WorkspaceHarness server, string id, string json) =>
        server.AsAda(HttpMethod.Post, $"/api/v1/projects/mdm/workspaces/{id}/store-sample", json);

    [Fact]
    public async Task The_store_program_runs_on_a_copy_with_the_seed_and_scale_and_its_entities_are_the_answer()
    {
        var fake = Fake();
        await using var server = await WorkspaceHarness.StartAsync(storeExecutable: fake);
        var id = await DraftAsync(server);

        var sampled = await Sample(server, id, """{"seed":7,"scale":20}""");

        Assert.Equal(HttpStatusCode.OK, sampled.Response.StatusCode);
        Assert.True((bool)sampled.Body!["ok"]!, sampled.Body.ToJsonString());
        Assert.Equal(7, (int)sampled.Body["seed"]!);
        var entity = Assert.Single(sampled.Body["entities"]!.AsArray())!;
        Assert.Equal("mdm.territory", (string)entity["table"]!);
        Assert.Equal("s7", (string)entity["rows"]![0]![0]!);
        Assert.Equal("project sample --seed 7 --scale 20 --limit 50 --format json", File.ReadAllText(Path.Combine(Path.GetDirectoryName(fake)!, "arguments.txt")).Trim());
        var folder = File.ReadAllText(Path.Combine(Path.GetDirectoryName(fake)!, "folder.txt")).Trim();
        Assert.Contains("ddw-store-", folder);
        Assert.False(Directory.Exists(folder), "the copy of the draft is removed");
    }

    [Fact]
    public async Task A_refusal_of_the_program_is_its_own_words_and_no_rows()
    {
        await using var server = await WorkspaceHarness.StartAsync(storeExecutable: Fake());
        var id = await DraftAsync(server);
        Assert.True((await server.AsAda(HttpMethod.Put, $"/api/v1/projects/mdm/workspaces/{id}/files/samples/broken.txt", """{"content":"x"}""")).Response.IsSuccessStatusCode);

        var sampled = await Sample(server, id, "{}");

        Assert.Equal(HttpStatusCode.OK, sampled.Response.StatusCode);
        Assert.False((bool)sampled.Body!["ok"]!);
        Assert.Equal("samples/mdm/territory.yaml, line 3: the row has 1 value, and the table has 2 columns.", (string)sampled.Body["error"]!);
        Assert.Empty(sampled.Body["entities"]!.AsArray());
    }

    [Fact]
    public async Task A_server_without_the_store_program_says_what_to_install_and_a_scale_out_of_range_is_refused()
    {
        await using var server = await WorkspaceHarness.StartAsync(storeExecutable: Path.Combine(Path.GetTempPath(), "no-such-dbdatastore"));
        var id = await DraftAsync(server);

        var missing = await Sample(server, id, "{}");
        Assert.Equal(HttpStatusCode.Conflict, missing.Response.StatusCode);
        Assert.Equal(StoreTool.Missing, (string)missing.Body!["error"]!);

        Assert.Equal(HttpStatusCode.BadRequest, (await Sample(server, id, """{"scale":0}""")).Response.StatusCode);
    }
}
