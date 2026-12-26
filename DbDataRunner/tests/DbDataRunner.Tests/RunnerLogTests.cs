using System.Net;
using System.Net.Sockets;
using DbDataKit.Logs;
using DbDataKit.Outbound;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DbDataRunner.Tests;

/// <summary>
/// Every logger of the Runner goes through its logger factory: the outbound list, made before the web host, writes to the Runner's log and its error
/// stream, at the Runner's levels, and a level set while it runs reaches the error stream as it reaches the log. The listener task processes talk to
/// writes there too.
/// </summary>
public sealed class RunnerLogTests
{
    [Fact]
    public async Task The_outbound_lists_refusal_reaches_the_log_and_the_error_stream_and_a_raise_reaches_the_error_stream()
    {
        await using var h = new RunnerHarness();
        h.Install(SamplePackage.Task("ok"));
        await h.StartAsync();
        var book = h.Services.GetRequiredService<LogBook>();

        // a connection whose secret names another address than its definition is refused whatever the list holds
        Assert.Throws<OutboundRefusedException>(() => h.Services.GetRequiredService<OutboundGate>()
            .RefuseMismatch("a test", "crm", new OutboundDestination("crm.example.com", 443), new OutboundDestination("other.example.com", 443)));
        var refused = book.Search(new LogQuery(From: DateTimeOffset.MinValue, Category: "DbDataRunner.Outbound")).Entries;
        Assert.Contains(refused, e => e.Message.Contains("the connection crm", StringComparison.Ordinal) && e.Message.Contains("other.example.com:443", StringComparison.Ordinal));
        Assert.Contains(h.Log, l => l.StartsWith("Warning: Outbound refused: the connection crm", StringComparison.Ordinal));

        var engine = h.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataRunner.Engine");
        engine.LogDebug("Before the raise.");
        book.Levels.Set("DbDataRunner.Engine", LogLevel.Debug, TimeSpan.FromMinutes(10), "omar");
        engine.LogDebug("During the raise.");
        Assert.Contains("Debug: During the raise.", h.Log);
        Assert.DoesNotContain("Debug: Before the raise.", h.Log);
    }

    [Fact]
    public async Task A_request_on_the_socket_tasks_talk_to_reaches_the_log_and_the_error_stream()
    {
        await using var h = new RunnerHarness();
        await h.StartAsync();
        var book = h.Services.GetRequiredService<LogBook>();
        // the framework's request lines are kept from warning up unless a level is raised for them
        book.Levels.Set("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Information, TimeSpan.FromMinutes(10), "omar");
        var socket = Path.Combine(h.Settings.ToHostSettings().SocketDirectory, "runner.sock");
        using var http = new HttpClient(new SocketsHttpHandler
        {
            ConnectCallback = async (_, ct) =>
            {
                var unix = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await unix.ConnectAsync(new UnixDomainSocketEndPoint(socket), ct);
                return new NetworkStream(unix, ownsSocket: true);
            },
        });

        using var request = new HttpRequestMessage(HttpMethod.Get, "http://runner/not-a-task-call") { Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
        using var answer = await http.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Contains(book.Search(new LogQuery(From: DateTimeOffset.MinValue, Category: "Microsoft.AspNetCore.Hosting.Diagnostics")).Entries,
            e => e.Message.Contains("/not-a-task-call", StringComparison.Ordinal));
        Assert.Contains(h.Log, l => l.StartsWith("Information: Request starting HTTP/2 GET http://runner/not-a-task-call", StringComparison.Ordinal));
    }
}
