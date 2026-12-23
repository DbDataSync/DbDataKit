using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Serving;
using DbDataKit.Serving.Notify;
using DbDataKit.Web.Trust;

namespace DbDataKit.Serving.Notify.Tests;

/// <summary>
/// The producer side of the result cache: a server that finished a dataset tells the Gateways it is linked with by <c>data.changed/1</c>, as itself (its suite certificate, no token), only the dataset and no row data; with no link nothing
/// is sent, and a failure is counted and retried once, never thrown. The Gateway's side is tested against a real Gateway in <c>DbDataGateway.Tests</c> (<c>GatewayDataChangedProducersTests</c>).
/// </summary>
public sealed class DataChangeNotifierTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("notify-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed record Seen(string Path, string Body, bool Token);

    /// <summary>A Gateway that records each call. The notifier sends each message from a task of its own, so two calls can arrive at once: the list is written under a lock (a bare
    /// <see cref="List{T}.Add"/> from two threads can lose one of them) and read as a copy.</summary>
    private sealed class FakeGateway(Func<int, HttpResponseMessage> answer) : HttpMessageHandler
    {
        private readonly List<Seen> _calls = [];

        public IReadOnlyList<Seen> Calls
        {
            get { lock (_calls) return [.. _calls]; }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            int count;
            lock (_calls)
            {
                _calls.Add(new Seen(request.RequestUri!.AbsolutePath, body, request.Headers.Contains(ManagementAuthentication.TokenHeader)));
                count = _calls.Count;
            }

            return answer(count);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    private sealed class Links(params GatewayLink[] all) : IGatewayLinks
    {
        public IReadOnlyList<GatewayLink> All() => all;
    }

    private static GatewayLink Link(string name = "edge") => new(name, new Uri("https://127.0.0.1:1"), name);

    private static Func<GatewayLink, CancellationToken, Task<HttpMessageHandler>> To(Func<GatewayLink, HttpMessageHandler> handler) => (link, _) => Task.FromResult(handler(link));

    private static DataChangeNotifier Notifier(IGatewayLinks links, FakeGateway gateway, TimeSpan? retry = null) =>
        new("sync", links, To(_ => gateway), null, new DataChangeNotifierOptions { RetryAfter = retry ?? TimeSpan.FromMilliseconds(20) });

    [Fact]
    public async Task A_server_with_no_link_sends_nothing()
    {
        var gateway = new FakeGateway(_ => Json(HttpStatusCode.OK, "{}"));
        await using var notifier = Notifier(new Links(), gateway);

        notifier.Publish([new DataChange("sqlserver://wh/sales.dbo.orders")]);
        await notifier.FlushAsync();

        Assert.Empty(gateway.Calls);
        Assert.Equal(new DataChangeStats(0, 0, 0, 0, null, null, null, 0), notifier.Stats);
    }

    [Fact]
    public async Task The_message_names_the_dataset_the_product_and_the_run_with_nothing_else_and_asks_to_be_ignored_where_it_is_not_served()
    {
        var gateway = new FakeGateway(_ => Json(HttpStatusCode.OK, """{"served":true}"""));
        await using var notifier = Notifier(new Links(Link()), gateway);

        notifier.Publish([new DataChange("sqlserver://wh/sales.dbo.orders", "run-7", DateTimeOffset.Parse("2026-11-12T08:00:00Z")), new DataChange("sqlserver://wh/sales.dbo.orders")]);
        await notifier.FlushAsync();

        var call = Assert.Single(gateway.Calls);
        Assert.Equal("/api/v1/cache/changed", call.Path);
        var sent = (JsonObject)JsonNode.Parse(call.Body)!;
        Assert.Equal(["message", "dataset", "product", "at", "run", "only_if_served"], sent.Select(p => p.Key).ToArray());
        Assert.Equal(("data.changed/1", "sqlserver://wh/sales.dbo.orders", "sync", "run-7", true), ((string)sent["message"]!, (string)sent["dataset"]!, (string)sent["product"]!, (string)sent["run"]!, (bool)sent["only_if_served"]!));
        Assert.True(DataChangedMessage.TryRead(call.Body, DateTimeOffset.UtcNow, out var notice, out var problem), problem);
        Assert.True(notice.OnlyIfServed);
        Assert.Equal(1, notifier.Stats.Sent);
    }

    [Fact]
    public async Task The_call_carries_no_token_since_the_server_calls_as_itself_by_its_certificate()
    {
        var gateway = new FakeGateway(_ => Json(HttpStatusCode.OK, "{}"));
        await using var notifier = Notifier(new Links(Link()), gateway);
        notifier.Publish([new DataChange("a/b"), new DataChange("a/c")]);
        await notifier.FlushAsync();

        Assert.Equal(2, gateway.Calls.Count);                                           // one call per dataset, sent at the same time
        Assert.All(gateway.Calls, c => Assert.False(c.Token));
    }

    [Fact]
    public async Task Every_linked_gateway_is_told_and_one_that_does_not_serve_the_dataset_is_counted_apart_from_a_failure()
    {
        var one = new FakeGateway(_ => Json(HttpStatusCode.OK, """{"served":true}"""));
        var two = new FakeGateway(_ => Json(HttpStatusCode.OK, """{"served":false}"""));
        await using var notifier = new DataChangeNotifier("build", new Links(Link("one"), Link("two")), To(p => p.Name == "one" ? one : two));

        notifier.Publish([new DataChange("a/b")]);
        await notifier.FlushAsync();

        Assert.Single(one.Calls);
        Assert.Single(two.Calls);
        var stats = notifier.Stats;
        Assert.Equal((1L, 1L, 0L, 0L, 2), (stats.Sent, stats.NotServed, stats.Retried, stats.Failed, stats.Links));
    }

    [Fact]
    public async Task A_gateway_that_is_down_is_tried_once_more_later_and_a_second_failure_is_a_counter_and_never_an_exception()
    {
        var down = new FakeGateway(_ => Json(HttpStatusCode.ServiceUnavailable, """{"error":"draining"}"""));
        await using var notifier = Notifier(new Links(Link()), down);

        notifier.Publish([new DataChange("a/b")]);
        await notifier.FlushAsync();

        Assert.Equal(2, down.Calls.Count);
        var stats = notifier.Stats;
        Assert.Equal((0L, 1L, 1L), (stats.Sent, stats.Failed, stats.Retried));
        Assert.Contains("503 draining", stats.LastFailure);
        Assert.NotNull(stats.LastFailureAt);

        var recovers = new FakeGateway(n => n == 1 ? Json(HttpStatusCode.BadGateway, "{}") : Json(HttpStatusCode.OK, "{}"));
        await using var second = Notifier(new Links(Link()), recovers);
        second.Publish([new DataChange("a/b")]);
        await second.FlushAsync();
        Assert.Equal((1L, 0L, 1L), (second.Stats.Sent, second.Stats.Failed, second.Stats.Retried));
    }

    [Fact]
    public async Task A_refusal_is_not_retried_and_an_unreachable_gateway_does_not_throw()
    {
        var refused = new FakeGateway(_ => Json(HttpStatusCode.Forbidden, """{"error":"This call needs the publisher role."}"""));
        await using var notifier = Notifier(new Links(Link()), refused);
        notifier.Publish([new DataChange("a/b")]);
        await notifier.FlushAsync();
        Assert.Single(refused.Calls);
        Assert.Equal((0L, 1L, 0L), (notifier.Stats.Sent, notifier.Stats.Failed, notifier.Stats.Retried));

        // nothing listens on this address
        await using var unreachable = new DataChangeNotifier("sync", new Links(Link()), To(_ => new SocketsHttpHandler()), null,
            new DataChangeNotifierOptions { RetryAfter = TimeSpan.FromMilliseconds(20), CallTimeout = TimeSpan.FromSeconds(2) });
        unreachable.Publish([new DataChange("a/b")]);
        await unreachable.FlushAsync();
        Assert.Equal((0L, 1L, 1L), (unreachable.Stats.Sent, unreachable.Stats.Failed, unreachable.Stats.Retried));
        Assert.Contains("could not be reached", unreachable.Stats.LastFailure);
    }

    private sealed class Unreadable : IGatewayLinks
    {
        public IReadOnlyList<GatewayLink> All() => throw new InvalidDataException("runner.yaml: `gateways` is not a list");
    }

    [Fact]
    public async Task A_list_of_links_that_cannot_be_read_fails_the_notice_and_not_the_caller()
    {
        await using var notifier = Notifier(new Unreadable(), new FakeGateway(_ => Json(HttpStatusCode.OK, "{}")));

        notifier.Publish([new DataChange("a/b")]);

        Assert.Equal(1, notifier.Stats.Failed);
        Assert.Contains("could not be read (InvalidDataException)", notifier.Stats.LastFailure);
    }

    [Fact]
    public void A_message_without_the_new_key_reads_as_before_and_a_key_that_is_not_a_boolean_is_refused()
    {
        Assert.True(DataChangedMessage.TryRead("""{"message":"data.changed/1","dataset":"a/b","product":"sync"}""", DateTimeOffset.UtcNow, out var plain, out _));
        Assert.False(plain.OnlyIfServed);
        Assert.False(DataChangedMessage.TryRead("""{"message":"data.changed/1","dataset":"a/b","product":"sync","only_if_served":"yes"}""", DateTimeOffset.UtcNow, out _, out var problem));
        Assert.Contains("only_if_served", problem);
    }
}
