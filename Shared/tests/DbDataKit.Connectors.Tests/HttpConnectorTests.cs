using System.Net;
using System.Text;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Http;
using DbDataKit.Connections.Http;
using DbDataKit.Runner.Kit.Http;

namespace DbDataKit.Connectors.Tests;

/// <summary>
/// The shipped HTTP connector called through the HTTP connection API, over a scripted API in memory: the connection's sign-in is added to every request and never to anything else; a full address or a path that climbs above the connection's is refused
/// and nothing is sent; pages are read one request at a time; a 429 waits as Retry-After says and is retried; a failure that is not a success is classified.
/// </summary>
public sealed class HttpConnectorTests
{
    private const string Key = "api-key-canary-31c9";

    /// <summary>An API in memory: each request is answered by <see cref="Answer"/> and kept.</summary>
    private sealed class ScriptedApi : HttpMessageHandler
    {
        public List<HttpRequestMessage> Seen { get; } = [];

        public List<string?> Bodies { get; } = [];

        public Func<HttpRequestMessage, int, HttpResponseMessage> Answer { get; set; } = (_, _) => Json("""{"ok":true}""");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen.Add(request);
            Bodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
            return Answer(request, Seen.Count);
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static (IHttpConnection Connection, ScriptedApi Api, List<TimeSpan> Waits) Open()
    {
        var api = new ScriptedApi();
        var waits = new List<TimeSpan>();
        var definition = Support.Load("schema: connection/2\nkind: http\nname: supplier\nendpoint: https://api.supplier.example/v1\nsign_in: { method: api_key, key_secret: env:KEY }\n");
        var connection = HttpConnector.Open(definition, Support.Secrets(new Dictionary<string, string> { ["KEY"] = Key }),
            new OutsideHttpOptions { Delay = (wait, _) => { waits.Add(wait); return Task.CompletedTask; } }, new HttpConnectionOptions(InnerHandler: api));
        return (connection, api, waits);
    }

    [Fact]
    public async Task A_request_goes_to_the_connections_address_with_its_sign_in_and_its_answer_comes_back_whole()
    {
        var (http, api, _) = Open();
        await using var _http = http;
        var response = await http.SendAsync(HttpApiRequest.Json("POST", "orders", new { Id = 7 }, idempotencyKey: "order-7") with { Query = [new("dry", "no"), new("skip", null)] });
        Assert.Equal(200, response.Status);
        Assert.True(response.Json().GetProperty("ok").GetBoolean());
        var sent = Assert.Single(api.Seen);
        Assert.Equal("https://api.supplier.example/v1/orders?dry=no", sent.RequestUri!.ToString());
        Assert.Equal(Key, sent.Headers.GetValues("X-Api-Key").Single());
        Assert.Equal("order-7", sent.Headers.GetValues("Idempotency-Key").Single());
        Assert.Equal("""{"id":7}""", api.Bodies.Single());
    }

    [Theory]
    [InlineData("https://other.example/steal", "address-outside-connection")]
    [InlineData("//other.example/steal", "address-outside-connection")]
    [InlineData("../admin/users", "path-outside-connection")]
    [InlineData("orders/%2e%2e/%2e%2e/admin", "path-outside-connection")]
    public async Task A_request_for_another_address_is_refused_and_nothing_is_sent(string path, string code)
    {
        var (http, api, _) = Open();
        await using var _http = http;
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => http.SendAsync(HttpApiRequest.Get(path)));
        Assert.Equal((ConnectionApiFailureKind.Permission, code), (refused.Failure.Kind, refused.Failure.Code));
        Assert.DoesNotContain("other.example", refused.Message, StringComparison.Ordinal);
        Assert.Empty(api.Seen);
    }

    [Fact]
    public async Task Pages_are_read_one_request_at_a_time_and_resume_where_a_page_said()
    {
        var (http, api, _) = Open();
        await using var _http = http;
        api.Answer = (request, _) => request.RequestUri!.Query.Contains("cursor=b", StringComparison.Ordinal)
            ? Json("""{"items":[{"id":2}],"next_cursor":null}""")
            : Json("""{"items":[{"id":1}],"next_cursor":"b"}""");

        var first = await http.PagesAsync("orders", new HttpCursorPaging { ItemsPath = "items" }).FirstAsync();
        Assert.Equal((1, "b"), (first.Number, first.Resume));
        Assert.Single(api.Seen);

        var rest = await http.PagesAsync("orders", new HttpCursorPaging { ItemsPath = "items" }, resumeFrom: first.Resume).ToListAsync();
        Assert.Equal([2], rest.SelectMany(p => p.Items).Select(i => i.GetProperty("id").GetInt32()));
        Assert.Null(rest.Last().Resume);
    }

    [Fact]
    public async Task A_429_waits_as_retry_after_says_and_the_retry_answers()
    {
        var (http, api, waits) = Open();
        await using var _http = http;
        api.Answer = (_, n) =>
        {
            if (n > 1) return Json("""{"ok":true}""");
            var busy = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            busy.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return busy;
        };
        Assert.Equal(200, (await http.SendAsync(HttpApiRequest.Get("orders"))).Status);
        Assert.Equal(2, api.Seen.Count);
        Assert.Contains(TimeSpan.FromSeconds(7), waits);
    }

    [Fact]
    public async Task An_answer_that_is_not_a_success_comes_back_with_its_body_so_the_caller_decides()
    {
        var (http, api, _) = Open();
        await using var _http = http;
        api.Answer = (_, _) => Json("""{"error":"sku A-17 is discontinued"}""", HttpStatusCode.UnprocessableContent);
        var response = await http.SendAsync(HttpApiRequest.Json("POST", "orders", new { Sku = "A-17" }));
        Assert.Equal((422, false), (response.Status, response.IsSuccess));
        Assert.Equal("sku A-17 is discontinued", response.Json().GetProperty("error").GetString());
        Assert.Equal((ConnectionApiFailureKind.Syntax, "http-422"), (response.Failure!.Kind, response.Failure.Code));
        Assert.Single(api.Seen);
    }

    [Fact]
    public async Task A_temporary_failure_is_retried_first_and_the_last_answer_comes_back()
    {
        var (http, api, waits) = Open();
        await using var _http = http;
        api.Answer = (_, _) => Json("""{"error":"maintenance"}""", HttpStatusCode.ServiceUnavailable);
        var response = await http.SendAsync(HttpApiRequest.Get("orders"));
        Assert.Equal(503, response.Status);
        Assert.Equal("maintenance", response.Json().GetProperty("error").GetString());
        Assert.Equal(new OutsideHttpOptions().MaxAttempts, api.Seen.Count);
        Assert.Equal(api.Seen.Count - 1, waits.Count);
    }

    [Fact]
    public async Task A_post_without_an_idempotency_key_is_not_retried_and_its_answer_comes_back()
    {
        var (http, api, _) = Open();
        await using var _http = http;
        api.Answer = (_, _) => Json("{}", HttpStatusCode.ServiceUnavailable);
        Assert.Equal(503, (await http.SendAsync(HttpApiRequest.Json("POST", "orders", new { Id = 1 }))).Status);
        Assert.Single(api.Seen);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, ConnectionApiFailureKind.NotFound, false)]
    [InlineData(HttpStatusCode.Unauthorized, ConnectionApiFailureKind.Login, false)]
    [InlineData(HttpStatusCode.Forbidden, ConnectionApiFailureKind.Permission, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, ConnectionApiFailureKind.Unavailable, true)]
    public async Task Ensure_success_throws_the_classified_failure_and_says_nothing_of_the_body(HttpStatusCode status, ConnectionApiFailureKind kind, bool temporary)
    {
        var (http, api, _) = Open();
        await using var _http = http;
        api.Answer = (_, _) => Json("""{"error":"secret-detail-canary"}""", status);
        var response = await http.SendAsync(HttpApiRequest.Get("orders"));
        var failed = Assert.Throws<ConnectionApiException>(() => response.EnsureSuccess());
        Assert.Equal((kind, "http-" + (int)status, temporary), (failed.Failure.Kind, failed.Failure.Code, failed.Failure.IsTemporary));
        Assert.DoesNotContain("canary", failed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ensure_success_returns_a_success_as_it_is()
    {
        var (http, _, _) = Open();
        await using var _http = http;
        var response = await http.SendAsync(HttpApiRequest.Get("orders"));
        Assert.Same(response, response.EnsureSuccess());
        Assert.Null(response.Failure);
    }

    [Fact]
    public void The_api_classifies_every_status_as_the_suites_http_connections_do()
    {
        for (var status = 100; status < 600; status++)
        {
            var response = new HttpApiResponse(status, new Dictionary<string, IReadOnlyList<string>>(), []);
            if (status is >= 200 and <= 299) { Assert.Null(response.Failure); continue; }
            var suite = HttpFailures.Classify((HttpStatusCode)status);
            Assert.Equal((suite.Kind.ToString(), suite.Code), (response.Failure!.Kind.ToString(), response.Failure.Code));
        }
    }

    [Fact]
    public async Task A_page_that_is_not_a_success_throws_the_classified_failure()
    {
        var (http, api, _) = Open();
        await using var _http = http;
        api.Answer = (_, _) => Json("{}", HttpStatusCode.NotFound);
        var failed = await Assert.ThrowsAsync<ConnectionApiException>(async () => await http.PagesAsync("orders", new HttpCursorPaging { ItemsPath = "items" }).FirstAsync());
        Assert.Equal((ConnectionApiFailureKind.NotFound, "http-404"), (failed.Failure.Kind, failed.Failure.Code));
    }

    [Fact]
    public void A_connection_of_another_kind_is_not_an_http_connection()
    {
        var sftp = Support.Load("schema: connection/2\nkind: sftp\nname: files\nfile_server: { host: files.example.com, root: /upload, host_keys: [\"SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\"] }\nsign_in: { method: basic, user: foo, password_secret: env:PW }\n");
        var refused = Assert.Throws<ConnectionApiException>(() => HttpConnector.Open(sftp, Support.Secrets(new Dictionary<string, string>())));
        Assert.Equal(ConnectionApiFailureKind.Unsupported, refused.Failure.Kind);
    }
}
