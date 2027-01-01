using System.Net;
using System.Reflection;
using DbDataKit.Authoring.Server;
using DbDataKit.Sql.Polyglot;

namespace DbDataWorkspace.Tests;

/// <summary>An engine that cannot load its SQL library answers a request with the library and the fix, not a bare 500.</summary>
[Collection(ServerCollection.Name)]
public sealed class WorkspaceBuildLibraryTests
{
    public class MissingLibraryEngine : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.Name == nameof(IBuildEngine.Create)
                ? new DbDataWorkspace.Server.InProcessBuildEngine().Create((string)args![0]!, (string)args[1]!, (CancellationToken)args[2]!)
                : throw new PolyglotLibraryMissingException("libpolyglot_sql_ffi.so");
    }

    [Fact]
    public async Task A_compile_with_no_SQL_library_names_the_library_and_the_script_that_fetches_it()
    {
        await using var server = await WorkspaceHarness.StartAsync(buildEngine: DispatchProxy.Create<IBuildEngine, MissingLibraryEngine>());
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", """{"id":"shop","kind":"build"}""")).Response.StatusCode);
        var id = (string)(await server.AsAda(HttpMethod.Post, "/api/v1/workspaces/shop/drafts", """{"name":"draft"}""")).Body!["id"]!;

        var compiled = await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/shop/drafts/{id}/projects/shop/compile", "{}");

        Assert.Equal(HttpStatusCode.Conflict, compiled.Response.StatusCode);
        var error = (string)compiled.Body!["error"]!;
        Assert.Contains("libpolyglot_sql_ffi.so", error);
        Assert.Contains("scripts/fetch-polyglot.sh", error);
    }
}
