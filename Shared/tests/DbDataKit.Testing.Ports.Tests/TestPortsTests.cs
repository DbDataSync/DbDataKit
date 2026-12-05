using System.Net;
using System.Net.Sockets;
using DbDataKit.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace DbDataKit.Testing.Ports.Tests;

/// <summary>A host given a port that something else took before it bound it is built again on a new port, and any other failure reaches the test.</summary>
public sealed class TestPortsTests
{
    private static WebApplication Host(int port)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        var app = builder.Build();
        app.MapGet("/", () => Results.Text("here"));
        return app;
    }

    private static TcpListener Held(out int port)
    {
        // held on purpose, for the length of the test: ExclusiveAddressUse on Windows only (false on Linux asks for SO_REUSEPORT)
        var held = new TcpListener(IPAddress.Loopback, 0);
        if (OperatingSystem.IsWindows()) held.ExclusiveAddressUse = true;
        held.Start();
        port = ((IPEndPoint)held.LocalEndpoint).Port;
        return held;
    }

    [Fact]
    public async Task A_start_on_a_port_taken_in_the_meantime_is_built_again_on_a_new_port()
    {
        // the port a test was handed is taken before its host binds it, as another connection or process can
        using var held = Held(out var taken);
        var ports = new List<int>();

        await using var app = await TestPorts.StartAsync(() =>
        {
            var port = ports.Count == 0 ? taken : TestPorts.Free();
            ports.Add(port);
            return Host(port);
        });

        Assert.Equal(2, ports.Count);
        using var http = new HttpClient();
        Assert.Equal("here", await http.GetStringAsync($"http://127.0.0.1:{ports[1]}/", TestContext.Current.CancellationToken));
        await app.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_port_that_stays_taken_fails_the_start_after_the_last_attempt_with_the_hosts_own_error()
    {
        using var held = Held(out var taken);
        var attempts = 0;

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => TestPorts.StartAsync(() =>
        {
            attempts++;
            return Host(taken);
        }));

        Assert.Equal(TestPorts.Attempts, attempts);
        Assert.True(TestPorts.IsAddressInUse(failure), failure.ToString());
    }

    [Fact]
    public async Task Another_failure_of_the_start_is_not_retried()
    {
        var attempts = 0;
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => TestPorts.StartAsync(() => { attempts++; return attempts; }, _ => throw new InvalidOperationException("not a port"), _ => ValueTask.CompletedTask));
        Assert.Equal(("not a port", 1), (failure.Message, attempts));
    }

    [Fact]
    public void Free_hands_each_port_out_once_below_the_range_of_outgoing_connections_and_it_is_free()
    {
        var ports = Enumerable.Range(0, 50).Select(_ => TestPorts.Free()).ToList();
        Assert.Equal(ports.Count, ports.Distinct().Count());
        Assert.All(ports, p => Assert.InRange(p, TestPorts.First, TestPorts.Last - 1));
        // free when handed out: a listener binds it
        var listener = new TcpListener(IPAddress.Loopback, ports[^1]);
        listener.Start();
        listener.Stop();
    }

    [Fact]
    public async Task An_http_listener_starts_on_a_free_port_and_answers()
    {
        var (listener, port) = TestPorts.StartHttpListener(p => $"http://127.0.0.1:{p}/");
        try
        {
            var answered = Task.Run(async () =>
            {
                var context = await listener.GetContextAsync();
                context.Response.StatusCode = 204;
                context.Response.Close();
            }, TestContext.Current.CancellationToken);
            using var http = new HttpClient();
            using var response = await http.GetAsync($"http://127.0.0.1:{port}/", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            await answered;
        }
        finally
        {
            listener.Close();
        }
    }

    [Fact]
    public async Task A_port_nothing_answers_on_refuses_a_connection()
    {
        using var socket = TestPorts.Unanswered(out var port);
        using var client = new TcpClient();
        var refused = await Assert.ThrowsAsync<SocketException>(() => client.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken).AsTask());
        Assert.Equal(SocketError.ConnectionRefused, refused.SocketErrorCode);
    }
}
