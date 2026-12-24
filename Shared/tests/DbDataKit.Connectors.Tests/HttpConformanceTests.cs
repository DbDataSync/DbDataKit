using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Http;
using DbDataKit.Connections.Http;
using DbDataKit.Jobs.Http;

namespace DbDataKit.Connectors.Tests;

/// <summary>
/// The conformance suite of the HTTP connection: the shipped HTTP connector, called through the HTTP connection API, against an API whose description is
/// known (the Swagger Petstore, whose OpenAPI description is the copy in <c>testenv/http-api/openapi.json</c>). The suite reads the description, creates,
/// reads, changes, finds and deletes a pet, reads a missing one as a not-found failure, and is refused a path outside the connection with nothing sent. It
/// runs against a Petstore in memory in every run, and against the real one in testenv's <c>http-api</c> profile (<c>testenv/testenv.sh up http-api</c>;
/// skipped without it, and failed with <c>DBDATAKIT_TEST_REQUIRE_CONNECTORS=true</c>, as the weekly conformance job sets it).
/// Design: docs/testing-environment.md#the-connection-conformance-suites
/// </summary>
public sealed class HttpConformanceTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // the description the API is known by, copied beside the tests from testenv/http-api/openapi.json
    private static JsonNode Known() => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "petstore-openapi.json")))!;

    [Fact]
    public async Task The_http_connector_passes_the_suite_against_a_petstore_in_memory()
    {
        var store = new FakePetStore(Known());
        var definition = Support.Load("schema: connection/2\nkind: http\nname: petstore\nendpoint: https://petstore.test/api/v3\n");
        await using var http = HttpConnector.Open(definition, Support.Secrets(new Dictionary<string, string>()), new OutsideHttpOptions(), new HttpConnectionOptions(InnerHandler: store));

        await SuiteAsync(http, () => store.Requests);
    }

    [Fact]
    public async Task The_http_connector_passes_the_suite_against_the_petstore_of_testenv()
    {
        var endpoint = Support.Var("DBDATAKIT_TEST_HTTP_API", "http-api");
        var definition = Support.Load($"schema: connection/2\nkind: http\nname: petstore\nendpoint: {endpoint}\n");
        await using var http = HttpConnector.Open(definition, Support.Secrets(new Dictionary<string, string>()), new OutsideHttpOptions(), new HttpConnectionOptions());

        await SuiteAsync(http, null);
    }

    /// <summary>The suite: what every HTTP connection does against the known API. <paramref name="sent"/> counts the requests that reached the API, where the test can see them.</summary>
    private static async Task SuiteAsync(IHttpConnection http, Func<int>? sent)
    {
        // the API is the one the suite knows: its version and every operation of its description
        var description = (await http.SendAsync(HttpApiRequest.Get("openapi.json"), Cancel)).EnsureSuccess();
        var live = JsonNode.Parse(description.Text)!;
        var known = Known();
        Assert.Equal(known["info"]!["version"]!.GetValue<string>(), live["info"]!["version"]!.GetValue<string>());
        Assert.Equal(Operations(known), Operations(live));

        // a pet is created, read, changed and found by its status
        var id = Random.Shared.NextInt64(1_000_000, 9_000_000);
        var created = (await http.SendAsync(HttpApiRequest.Json("POST", "pet", new { id, name = "Rex", photoUrls = Array.Empty<string>(), status = "available" }), Cancel)).EnsureSuccess();
        Assert.Equal("Rex", created.Json().GetProperty("name").GetString());
        var read = (await http.SendAsync(HttpApiRequest.Get($"pet/{id}"), Cancel)).EnsureSuccess();
        Assert.Equal((id, "Rex", "available"), (read.Json().GetProperty("id").GetInt64(), read.Json().GetProperty("name").GetString(), read.Json().GetProperty("status").GetString()));
        var changed = (await http.SendAsync(HttpApiRequest.Json("PUT", "pet", new { id, name = "Max", photoUrls = Array.Empty<string>(), status = "sold" }), Cancel)).EnsureSuccess();
        Assert.Equal("Max", changed.Json().GetProperty("name").GetString());
        var sold = (await http.SendAsync(HttpApiRequest.Get("pet/findByStatus", new KeyValuePair<string, string?>("status", "sold")), Cancel)).EnsureSuccess();
        Assert.Contains(sold.Json().EnumerateArray(), pet => pet.GetProperty("id").GetInt64() == id && pet.GetProperty("name").GetString() == "Max");

        // deleted, it is a not-found failure, which says nothing of the body
        (await http.SendAsync(new HttpApiRequest("DELETE", $"pet/{id}"), Cancel)).EnsureSuccess();
        var gone = await http.SendAsync(HttpApiRequest.Get($"pet/{id}"), Cancel);
        Assert.Equal(404, gone.Status);
        Assert.Equal(ConnectionApiFailureKind.NotFound, gone.Failure!.Kind);
        var thrown = Assert.Throws<ConnectionApiException>(() => gone.EnsureSuccess());
        Assert.DoesNotContain("Pet not found", thrown.Message, StringComparison.Ordinal);

        // a path above the connection's is refused, and nothing is sent
        var before = sent?.Invoke();
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => http.SendAsync(HttpApiRequest.Get("../../admin"), Cancel));
        Assert.Equal((ConnectionApiFailureKind.Permission, "path-outside-connection"), (refused.Failure.Kind, refused.Failure.Code));
        if (sent is not null) Assert.Equal(before, sent());
    }

    // each operation of a description, as "METHOD path", in order
    private static string[] Operations(JsonNode description) =>
        [.. description["paths"]!.AsObject().SelectMany(p => p.Value!.AsObject().Select(o => $"{o.Key.ToUpperInvariant()} {p.Key}")).Order(StringComparer.Ordinal)];

    /// <summary>
    /// The Petstore's operations the suite uses, in memory, answering as the real one does: its description, and pets created, read, changed, found by
    /// status and deleted, with "Pet not found" and a 404 for a pet it does not have.
    /// </summary>
    private sealed class FakePetStore(JsonNode description) : HttpMessageHandler
    {
        private readonly Dictionary<long, JsonObject> _pets = [];

        public int Requests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var path = request.RequestUri!.AbsolutePath;
            const string Base = "/api/v3/";
            if (!path.StartsWith(Base, StringComparison.Ordinal)) return Text(HttpStatusCode.NotFound, "Not found");
            var rest = path[Base.Length..];
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            switch (request.Method.Method, rest)
            {
                case ("GET", "openapi.json"):
                    return Json(description.ToJsonString());
                case ("POST", "pet"):
                    {
                        var pet = JsonNode.Parse(body!)!.AsObject();
                        pet["tags"] ??= new JsonArray();
                        _pets[pet["id"]!.GetValue<long>()] = pet;
                        return Json(pet.ToJsonString());
                    }
                case ("PUT", "pet"):
                    {
                        var pet = JsonNode.Parse(body!)!.AsObject();
                        var id = pet["id"]!.GetValue<long>();
                        if (!_pets.ContainsKey(id)) return Text(HttpStatusCode.NotFound, "Pet not found");
                        pet["tags"] ??= new JsonArray();
                        _pets[id] = pet;
                        return Json(pet.ToJsonString());
                    }
                case ("GET", "pet/findByStatus"):
                    {
                        var status = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["status"];
                        return Json(new JsonArray([.. _pets.Values.Where(p => p["status"]?.GetValue<string>() == status).Select(p => (JsonNode)p.DeepClone())]).ToJsonString());
                    }
                case (var method, var pet) when pet.StartsWith("pet/", StringComparison.Ordinal) && long.TryParse(pet["pet/".Length..], out var id):
                    if (method == "DELETE")
                    {
                        _pets.Remove(id);
                        return Text(HttpStatusCode.OK, "Pet deleted");
                    }
                    return method == "GET" && _pets.TryGetValue(id, out var found) ? Json(found.ToJsonString()) : Text(HttpStatusCode.NotFound, "Pet not found");
                default:
                    return Text(HttpStatusCode.NotFound, "Not found");
            }
        }

        private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        private static HttpResponseMessage Text(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "text/plain") };
    }
}
