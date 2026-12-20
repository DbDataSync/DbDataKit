using System.Net;
using System.Security.Cryptography;
using DbDataKit.Secrets.Store;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Time.Testing;

namespace DbDataKit.Hosting.Tests;

/// <summary>A service's first step behind the Windows front: it believes the front's header only when it checks with the service's key.</summary>
public sealed class HostFrontTests
{
    private static readonly byte[] Key = HostFrontHeader.KeyFrom(RandomNumberGenerator.GetBytes(32));

    private static async Task<(WebApplication App, HttpClient Client)> Service(HostFrontKeys? keys, TimeProvider clock)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.UseHostFront(keys, clock);
        app.Run(async context =>
        {
            var front = HostFront.Of(context);
            await context.Response.WriteAsync($"{context.Connection.RemoteIpAddress}|{front?.Account?.Sid}|{context.Request.Headers[HostFrontHeader.Name]}");
        });
        await app.StartAsync();
        return (app, app.GetTestClient());
    }

    private static string Header(DateTimeOffset now, byte[] key, FrontAccount? account = null) =>
        HostFrontHeader.Sign(new FrontClaims("10.20.30.40", 50000, "suite.example.com:7800", account, now.ToUnixTimeMilliseconds()), key);

    private static async Task<string> Get(HttpClient client, string? header)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        if (header is not null) request.Headers.TryAddWithoutValidation(HostFrontHeader.Name, header);
        return await (await client.SendAsync(request)).Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task A_request_the_front_signed_has_the_clients_address_and_the_person_and_the_header_is_gone()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var (app, client) = await Service(new HostFrontKeys(() => [Key], clock), clock);
        await using var _ = app;
        var answer = await Get(client, Header(clock.GetUtcNow(), Key, new FrontAccount("S-1-5-21-9-1001", @"CORP\ada", "ada@corp.example", [])));
        Assert.Equal("10.20.30.40|S-1-5-21-9-1001|", answer);
    }

    [Fact]
    public async Task A_header_the_service_does_not_believe_is_removed_and_signs_nobody_in()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var (app, client) = await Service(new HostFrontKeys(() => [Key], clock), clock);
        await using var _ = app;
        var forged = Header(clock.GetUtcNow(), HostFrontHeader.KeyFrom(RandomNumberGenerator.GetBytes(32)), new FrontAccount("S-1-5-21-9-500", @"CORP\admin", null, []));
        var answer = await Get(client, forged);
        Assert.DoesNotContain("S-1-5-21-9-500", answer);
        Assert.DoesNotContain("10.20.30.40", answer);
        Assert.EndsWith("||", answer);
    }

    [Fact]
    public async Task A_service_without_a_host_removes_the_header_and_believes_nothing_of_it()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var (app, client) = await Service(null, clock);
        await using var _ = app;
        Assert.EndsWith("||", await Get(client, Header(clock.GetUtcNow(), Key)));
    }

    [Fact]
    public async Task After_a_rotation_of_the_master_key_the_service_asks_its_host_again_and_takes_the_new_key()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var rotated = HostFrontHeader.KeyFrom(RandomNumberGenerator.GetBytes(32));
        var current = Key;
        var asked = 0;
        var (app, client) = await Service(new HostFrontKeys(() => { asked++; return [current]; }, clock), clock);
        await using var _ = app;
        Assert.StartsWith("10.20.30.40|", await Get(client, Header(clock.GetUtcNow(), Key)));
        current = rotated;
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.StartsWith("10.20.30.40|", await Get(client, Header(clock.GetUtcNow(), rotated)));
        Assert.Equal(2, asked);
        // a header no key checks asks again at most once a minute
        Assert.EndsWith("||", await Get(client, Header(clock.GetUtcNow(), Key)));
        Assert.Equal(2, asked);
    }
}
