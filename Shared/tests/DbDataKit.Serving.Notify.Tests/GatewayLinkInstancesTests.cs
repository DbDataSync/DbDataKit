using System.Net;
using DbDataKit.Serving.Notify;

namespace DbDataKit.Serving.Notify.Tests;

/// <summary>
/// A Gateway group with several instances, as a server's links name it: one entry per instance in the list, one link per group, and a notice that goes to
/// an instance that answers when the one it tried first cannot be connected to.
/// </summary>
public sealed class GatewayLinkInstancesTests
{
    private const string First = "https://127.0.0.1:7810";
    private const string Second = "https://127.0.0.2:7810";

    /// <summary>The instances of a group: each records the calls it gets, and one that is down refuses the connection.</summary>
    private sealed class Instances : HttpMessageHandler
    {
        private readonly List<string> _asked = [];
        public HashSet<string> Down { get; } = new(StringComparer.Ordinal);

        public IReadOnlyList<string> Asked
        {
            get { lock (_asked) return [.. _asked]; }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var at = request.RequestUri!.GetLeftPart(UriPartial.Authority);
            lock (_asked) _asked.Add(at + request.RequestUri.AbsolutePath);
            if (Down.Contains(at)) throw new HttpRequestException(HttpRequestError.ConnectionError, $"No connection could be made to {at}.");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"served":true}""", System.Text.Encoding.UTF8, "application/json") });
        }
    }

    [Fact]
    public void The_entries_of_one_group_are_one_link_with_each_instances_address_in_order()
    {
        var links = new GatewayLinkList(() => [$"gateway/edge {First}", "gateway/eu https://eu.example.com:7810", $"gateway/edge {Second}", "not a gateway"]).All();

        Assert.Equal(["edge", "eu"], links.Select(l => l.Group));
        var edge = links[0];
        Assert.Equal(new Uri(First + "/"), edge.Url);
        Assert.Equal([new Uri(First + "/"), new Uri(Second + "/")], edge.Addresses);
        Assert.Equal([links[1].Url], links[1].Addresses);
    }

    [Fact]
    public async Task A_notice_goes_to_another_instance_when_the_first_cannot_be_reached_and_the_next_notice_goes_there_first()
    {
        var instances = new Instances();
        instances.Down.Add(First);
        var links = new GatewayLinkList(() => [$"gateway/edge {First}", $"gateway/edge {Second}"]);
        await using var notifier = new DataChangeNotifier("runner", links, GatewayCalls.ToAnyInstance((_, _) => Task.FromResult<HttpMessageHandler>(instances)), null,
            new DataChangeNotifierOptions { RetryAfter = TimeSpan.FromMilliseconds(20) });

        notifier.Publish([new DataChange("sqlserver://wh/Sales.dbo.orders")]);
        await notifier.FlushAsync();
        Assert.Equal((1L, 0L, 0L), (notifier.Stats.Sent, notifier.Stats.Failed, notifier.Stats.Retried));
        Assert.Equal([First, Second], instances.Asked.Select(a => new Uri(a).GetLeftPart(UriPartial.Authority)));

        notifier.Publish([new DataChange("sqlserver://wh/Sales.dbo.customers")]);
        await notifier.FlushAsync();
        Assert.Equal(Second, new Uri(instances.Asked[^1]).GetLeftPart(UriPartial.Authority));
        Assert.Equal(3, instances.Asked.Count);
    }

    [Fact]
    public async Task A_notice_none_of_whose_instances_answers_is_a_failure_that_names_each()
    {
        var instances = new Instances();
        instances.Down.Add(First);
        instances.Down.Add(Second);
        await using var notifier = new DataChangeNotifier("runner", new GatewayLinkList(() => [$"gateway/edge {First}", $"gateway/edge {Second}"]),
            GatewayCalls.ToAnyInstance((_, _) => Task.FromResult<HttpMessageHandler>(instances)), null, new DataChangeNotifierOptions { RetryAfter = TimeSpan.FromMilliseconds(20) });

        notifier.Publish([new DataChange("sqlserver://wh/Sales.dbo.orders")]);
        await notifier.FlushAsync();
        Assert.Equal(1L, notifier.Stats.Failed);
        Assert.Equal(4, instances.Asked.Count);
    }
}
