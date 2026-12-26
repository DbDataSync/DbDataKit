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

    /// <summary>
    /// The level and the days of the Runner's log are the logs: section of runner.yaml in its copy of the group's configuration folder: read at the start,
    /// and read again when the console sends the folder, so a level kept on the Logs page applies without a restart. A section the file does not take is
    /// refused with the folder, and the log keeps what it had.
    /// </summary>
    [Fact]
    public async Task The_logs_section_of_runner_yaml_sets_the_level_at_the_start_and_again_when_the_console_sends_the_folder()
    {
        await using var h = new RunnerHarness();
        File.WriteAllText(Path.Combine(h.Settings.Volume, DbDataKit.Runner.Api.RunnerGroupConfig.FileName), "schema: runner/2\nlogs:\n  level: warning\n");
        await h.StartAsync();
        var book = h.Services.GetRequiredService<LogBook>();
        Assert.Equal(LogLevel.Warning, book.Levels.Start);

        async Task<(System.Net.HttpStatusCode Status, System.Text.Json.Nodes.JsonNode? Body)> Send(string text, char commit)
        {
            var (_, read) = await h.GetAsync(DbDataKit.Config.Git.ConfigCopyApi.Route, DbDataKit.Web.Trust.ServerRole.Admin);
            var files = new Dictionary<string, string> { [DbDataKit.Runner.Api.RunnerGroupConfig.FileName] = text };
            return await h.CallAsync(HttpMethod.Put, DbDataKit.Config.Git.ConfigCopyApi.Route, DbDataKit.Web.Trust.ServerRole.Admin, new Dictionary<string, object?>
            {
                ["commit"] = new string(commit, 40), ["digest"] = DbDataKit.Config.Git.LocalConfigCopy.Digest(files), ["basis"] = (string)read!["local_digest"]!, ["from"] = "console-1", ["files"] = files,
            });
        }

        var (sent, _) = await Send("schema: runner/2\nlogs:\n  level: debug\n  keep_days: 30\n", 'a');
        Assert.Equal(System.Net.HttpStatusCode.OK, sent);
        Assert.Equal(LogLevel.Debug, book.Levels.Start);
        Assert.Equal(30, book.Settings.KeepDays);

        var (refused, body) = await Send("schema: runner/2\nlogs:\n  level: loud\n", 'b');
        Assert.False(refused == System.Net.HttpStatusCode.OK);
        Assert.Contains("runner.yaml: logs.level", (string?)body!["error"], StringComparison.Ordinal);
        Assert.Equal(LogLevel.Debug, book.Levels.Start);
    }

    [Fact]
    public async Task A_logs_section_left_in_server_yaml_stops_the_start_naming_runner_yaml()
    {
        await using var h = new RunnerHarness();
        File.AppendAllText(h.Settings.ServerYaml, "\nlogs:\n  level: warning\n");
        var refused = await Assert.ThrowsAsync<LogSettingsException>(h.StartAsync);
        Assert.StartsWith("server.yaml: the `logs:` section", refused.Message, StringComparison.Ordinal);
        Assert.Contains("runner.yaml of the Runner group's configuration folder", refused.Message, StringComparison.Ordinal);
    }
}
