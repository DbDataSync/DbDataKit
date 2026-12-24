using DbDataKit.Outbound;

namespace DbDataKit.Delivery.Tests;

/// <summary>A channel checks the host and port it connects to against its service's outbound list first: an address off the list is a permanent failure that names it, and nothing is sent.</summary>
public sealed class DeliveryOutboundTests : IDisposable
{
    private readonly List<IDisposable> _disposables = [];
    private readonly List<(string Host, int Port)> _checked = [];

    public void Dispose()
    {
        foreach (var d in _disposables) d.Dispose();
    }

    private IDeliveryChannel Channel(DbDataKit.Connections.ConnectionDefinition definition, MapResolver resolver, OutboundGate gate)
    {
        var channels = new DeliveryChannels(TestConnections.Settings($"{{\"hook\": \"{definition.Name}\"}}"), new FixedDeliveryConnections([definition]), DeliveryKinds.Default(), resolver, new SecretScrubber(), TimeProvider.System)
        {
            Outbound = (host, port) => { _checked.Add((host, port)); gate.Check("delivery.send", host, port); },
        };
        return channels.Find("hook")!;
    }

    private static DeliveryPayload Payload() =>
        new(Guid.Parse("0197f2c4-1111-7000-8000-000000000002"), "hook", ["ana@example.com"], "Weekly sales", "Revenue is up.", null, null, [], 1);

    [Fact]
    public async Task A_webhook_on_the_list_is_sent_and_one_off_it_is_refused_before_it_connects()
    {
        var http = new LocalHttp();
        _disposables.Add(http);
        var (definition, resolver) = WebhookChannelTests.Connection("slack", http.Url(), ["127.0.0.1"]);

        var sent = await Channel(definition, resolver, new OutboundGate(OutboundList.Parse([$"tcp://127.0.0.1:{http.Port}"], "outbound.yml"), "console")).SendAsync(Payload(), default);
        Assert.Equal(DeliveryOutcome.Sent, sent.Outcome);
        Assert.Contains(("127.0.0.1", http.Port), _checked);

        var refused = await Channel(definition, resolver, new OutboundGate(OutboundList.Parse(["https://api.example.com"], "outbound.yml"), "console")).SendAsync(Payload(), default);
        Assert.Equal(DeliveryOutcome.Permanent, refused.Outcome);
        Assert.Contains($"127.0.0.1:{http.Port}", refused.Detail);
        Assert.Contains("delivery.send", refused.Detail);
        Assert.Single(http.Seen);
    }

    [Fact]
    public async Task A_mail_server_off_the_list_is_refused_before_it_connects()
    {
        var yaml = "schema: connection/2\nkind: smtp\nname: mail-main\nsmtp:\n  host: mail.example.invalid\n  port: 2525\n  tls: starttls\n  sender: \"DbData <noreply@example.com>\"\n";
        var refused = await Channel(TestConnections.Load(yaml), new MapResolver([]), new OutboundGate(OutboundList.Parse(["https://api.example.com"], "outbound.yml"), "console")).SendAsync(Payload(), default);

        Assert.Equal(DeliveryOutcome.Permanent, refused.Outcome);
        Assert.Contains("mail.example.invalid:2525", refused.Detail);
        Assert.Equal([("mail.example.invalid", 2525)], _checked);
    }
}
