using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace DbDataKit.Jobs.Testing.Tests;

// What a recorder keeps of a client's exchanges, and what it never keeps: a sign-in header, a credential in the address, a cookie, a secret the process knows.

public sealed class HttpRecorderTests
{
    private const string Token = "tok-4f1d-very-secret";

    /// <summary>The API at the other end: answers from a function, and keeps what it was sent.</summary>
    private sealed class Api(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Seen { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        return response;
    }

    private static string Redact(string text) => text.Replace(Token, "***", StringComparison.Ordinal);

    [Fact]
    public async Task A_recording_holds_no_sign_in_header_no_credential_in_the_address_no_cookie_and_no_secret_the_process_knows()
    {
        var api = new Api(_ =>
        {
            var response = Json($$"""{"orders":[{"id":1}],"echo":"{{Token}}"}""");
            response.Headers.Add("Set-Cookie", "session=abc");
            response.Headers.Add("X-Request-Id", "r-1");
            response.Headers.Add("X-Auth-Token", Token);
            return response;
        });
        var recorder = new HttpRecorder(Redact) { InnerHandler = api };
        using var client = new HttpClient(recorder);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://user:pw@api.example.test/v1/orders?page=1&api_key={Token}") { Content = new StringContent($$"""{"password":"{{Token}}"}""") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        request.Headers.Add("Cookie", "session=abc");

        using var answer = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Contains(Token, await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));   // the caller gets the answer as it came
        Assert.Single(api.Seen);

        Assert.Null(recorder.Truncated);
        var file = recorder.Recording("https://api.example.test/").ToJson();
        Assert.DoesNotContain(Token, file);
        Assert.DoesNotContain("Bearer", file);
        Assert.DoesNotContain("session=abc", file);
        Assert.DoesNotContain("Set-Cookie", file, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("X-Auth-Token", file, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("api_key", file);
        Assert.DoesNotContain("user:pw", file);
        Assert.DoesNotContain("password", file);
        Assert.Contains("X-Request-Id", file, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("https://api.example.test/v1/orders?page=1", file);
        Assert.Contains("\"endpoint\": \"https://api.example.test/\"", file);

        // the file loads and replays: the request is matched without the credential the job sends
        var replay = new RecordedHttp(HttpRecording.Parse(file, "orders.json"));
        using var replayed = replay.Client();
        using var again = await replayed.PostAsync($"https://api.example.test/v1/orders?page=1&api_key={Token}", new StringContent("{}"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Contains("\"orders\"", await again.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_endpoint_that_holds_a_secret_is_left_out_and_binary_answers_are_kept_as_base64()
    {
        var api = new Api(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0xff, 0xfe, 0x00, 0x01]) { Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") } } });
        var recorder = new HttpRecorder(Redact) { InnerHandler = api };
        using var client = new HttpClient(recorder);
        using var _ = await client.GetAsync("https://api.example.test/file", TestContext.Current.CancellationToken);

        var recording = recorder.Recording($"https://api.example.test/{Token}/");
        Assert.Null(recording.Endpoint);
        Assert.Equal(Convert.ToBase64String([0xff, 0xfe, 0x00, 0x01]), Assert.Single(recording.Entries).BodyBase64);
    }

    [Fact]
    public async Task Recording_stops_at_its_limit_and_the_caller_still_gets_every_answer_whole()
    {
        var big = new string('x', 5000);
        var api = new Api(r => Json(r.RequestUri!.AbsolutePath == "/small" ? "{\"a\":1}" : $"{{\"b\":\"{big}\"}}"));
        var recorder = new HttpRecorder(maxBytes: 1000) { InnerHandler = api };
        using var client = new HttpClient(recorder);

        Assert.Equal("{\"a\":1}", await client.GetStringAsync("https://api.example.test/small", TestContext.Current.CancellationToken));
        Assert.Equal($"{{\"b\":\"{big}\"}}", await client.GetStringAsync("https://api.example.test/big", TestContext.Current.CancellationToken));
        Assert.Equal("{\"a\":1}", await client.GetStringAsync("https://api.example.test/small", TestContext.Current.CancellationToken));

        Assert.Equal(1, recorder.Count);                                                      // nothing after the answer that passed the limit
        Assert.Contains("1000 bytes", recorder.Truncated);
    }

    [Fact]
    public void The_loader_refuses_a_header_whose_name_says_it_holds_a_credential()
    {
        foreach (var name in new[] { "Authorization", "X-Api-Key", "X-Session-Id", "X-CSRF-Token", "Proxy-Authorization", "X-Amz-Signature" })
        {
            Assert.True(HttpRecording.IsSecretHeader(name), name);
            var refused = Assert.Throws<RecordingException>(() => new HttpRecording().Add("GET", "https://a.test/x", headers: new Dictionary<string, string> { [name] = "v" }));
            Assert.Contains(name, refused.Message);
        }

        Assert.False(HttpRecording.IsSecretHeader("Content-Type"));
        Assert.False(HttpRecording.IsSecretHeader("X-Request-Id"));
    }

    [Fact]
    public void A_recording_keeps_the_channel_of_the_run_that_made_it_and_refuses_an_empty_one()
    {
        var file = new HttpRecording { Channel = "prod" }.Add("GET", "https://api.test/orders", json: "{}").ToJson();
        Assert.Contains("\"channel\": \"prod\"", file, StringComparison.Ordinal);
        Assert.Equal("prod", HttpRecording.Parse(file).Channel);
        Assert.Null(HttpRecording.Parse("""{"schema":"http-recording/1","entries":[]}""").Channel);
        var empty = Assert.Throws<RecordingException>(() => HttpRecording.Parse("""{"schema":"http-recording/1","channel":" ","entries":[]}""", "x.json"));
        Assert.Contains("'x.json'", empty.Message, StringComparison.Ordinal);
        Assert.Contains("channel", empty.Message, StringComparison.Ordinal);
    }
}
