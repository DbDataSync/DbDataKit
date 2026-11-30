using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DbDataKit.Web.Trust;

/// <summary>
/// What a server tells a console that is waiting to hear of it: who it is, the port its management API is on, its host name, a single-use code that lets the console pair once an administrator there confirms, and, only when the
/// host name is not enough, the whole address to use (<see cref="ConsoleAnnouncer.AdvertiseVariable"/>). The console reaches the server by name when the name resolves for it, so a server that gets a new IP address stays paired;
/// when it does not resolve, the console uses the address the announcement came from.
/// </summary>
public sealed record Announcement(string Product, string InstanceId, string Name, int Port, string? Host, string? Url, string Code, DateTimeOffset Expires, string? BundleToken = null);

/// <summary>
/// A server that offers itself to a console (plan 13a, L03): when <see cref="UrlVariable"/> names a console's announce address (a private port of the console, reachable only on the network the two share, such as a compose network; the console
/// listens on the port of the same variable, so one setting shared by a whole compose file is all there is) and this server has
/// no console paired, it repeats an <see cref="Announcement"/> every <see cref="Interval"/> until one is. The console lists the server as pending; nothing is paired until an administrator confirms it there, and the code it carries expires in minutes and works once.
/// </summary>
public sealed class ConsoleAnnouncer(string product, string instanceId, string name, Func<int?> port, Uri? advertise, Uri console, IPairedClientStore clients, IPairingCodeStore codes, TimeProvider? clock = null, string? hostName = null, string? bundleTokenFile = null)
{
    public const string UrlVariable = "DBDATAKIT_ANNOUNCE_URL";
    public const string AdvertiseVariable = "DBDATAKIT_ADVERTISE_URL";
    public const string NameVariable = "DBDATAKIT_INSTANCE_NAME";
    /// <summary>The file that holds the single-machine bundle's token (plan 23a FQ18, D8): a server installed beside its console puts the token in its announcement and the console pairs with it by itself; read at every announcement, so a rotated token is used at once.</summary>
    public const string BundleTokenFileVariable = "DBDATAKIT_BUNDLE_TOKEN_FILE";
    public const string Path = "/announce";
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Renew = TimeSpan.FromMinutes(3);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private PairingCode? _code;
    /// <summary>The announcer this environment asks for, or null when it asks for none (or does not say where the server can be reached, which a console needs).</summary>
    public static ConsoleAnnouncer? FromEnvironment(string product, string instanceId, Func<int?> port, IPairedClientStore clients, IPairingCodeStore codes, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        if (!Uri.TryCreate(environment(UrlVariable), UriKind.Absolute, out var console) || console.Scheme is not ("http" or "https")) return null;
        // optional: the address the console should use when the one it sees the announcement come from is not it (a gateway or published port in between)
        Uri? advertise = Uri.TryCreate(environment(AdvertiseVariable), UriKind.Absolute, out var given) && given.Scheme == Uri.UriSchemeHttps ? given : null;
        return new ConsoleAnnouncer(product, instanceId, environment(NameVariable) is { Length: > 0 } named ? named : product, port, advertise, console, clients, codes, bundleTokenFile: environment(BundleTokenFileVariable));
    }

    /// <summary>Tells the console once, unless a console is paired already. Returns whether the console took the announcement.</summary>
    public async Task<bool> AnnounceOnceAsync(HttpClient http, CancellationToken cancellationToken = default)
    {
        if (clients.All().Any(c => c.Kind == ClientKind.Console)) return false;
        if (port() is not { } listening) return false; // the server has not bound its port yet
        var now = _clock.GetUtcNow();
        // a new code when the one held is about to lapse, or the server's waiting codes were cancelled (five wrong codes cancel them all)
        if (_code is null || _code.ExpiresAt - now < Renew || codes.Pending() == 0)
            _code = codes.Create(ServerRole.Admin, null, Lifetime);
        var announcement = new Announcement(product, instanceId, name, listening, hostName ?? System.Net.Dns.GetHostName(), advertise?.AbsoluteUri.TrimEnd('/'), _code.Code, _code.ExpiresAt, ReadBundleToken());
        try
        {
            using var response = await http.PostAsJsonAsync(new Uri(console, Path), announcement, Json, cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return false; }
    }

    /// <summary>The bundle token, or null when no file is named or it cannot be read (the announcement then simply waits for an administrator, as any other).</summary>
    private string? ReadBundleToken()
    {
        if (string.IsNullOrWhiteSpace(bundleTokenFile)) return null;
        try { return File.ReadAllText(bundleTokenFile).Trim() is { Length: > 0 } token ? token : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Announces every <see cref="Interval"/> until the host stops. With the server's outbound gate, the announcement goes through it; while the console's address is not on the list,
    /// nothing is sent and the refusal is logged and audited once, not at every interval.
    /// </summary>
    public async Task RunAsync(CancellationToken stopping, DbDataKit.Outbound.OutboundGate? outbound = null)
    {
        using var http = new HttpClient(outbound is null ? new SocketsHttpHandler() : outbound.CreateHttpHandler(DbDataKit.Outbound.OutboundReasons.AnnounceOperation)) { Timeout = TimeSpan.FromSeconds(10) };
        using var timer = new PeriodicTimer(Interval);
        var refused = false;
        do
        {
            if (outbound is not null && DbDataKit.Outbound.OutboundDestination.FromUri(console) is { } destination && !outbound.IsAllowed(destination))
            {
                if (!refused)
                {
                    refused = true;
                    try { outbound.Check(DbDataKit.Outbound.OutboundReasons.AnnounceOperation, destination); }
                    catch (DbDataKit.Outbound.OutboundRefusedException) { /* logged and audited by the gate; the next interval asks the list again */ }
                }
                continue;
            }

            refused = false;
            await AnnounceOnceAsync(http, stopping).ConfigureAwait(false);
        }
        while (await WaitAsync(timer, stopping).ConfigureAwait(false));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken stopping)
    {
        try { return await timer.WaitForNextTickAsync(stopping).ConfigureAwait(false); }
        catch (OperationCanceledException) { return false; }
    }
}

public static class ConsoleAnnouncing
{
    /// <summary>Starts the announcer the environment asks for (if any) when the host has started, and stops it with the host.</summary>
    public static IEndpointRouteBuilder AnnounceToConsole(this IEndpointRouteBuilder app, string product, string instanceId, int port, IPairedClientStore clients, IPairingCodeStore codes) =>
        app.AnnounceToConsole(product, instanceId, () => port, clients, codes);

    /// <summary>As above, for a server that learns its port only once it is listening.</summary>
    public static IEndpointRouteBuilder AnnounceToConsole(this IEndpointRouteBuilder app, string product, string instanceId, Func<int?> port, IPairedClientStore clients, IPairingCodeStore codes) =>
        app.AnnounceToConsole(product, instanceId, port, clients, codes, environment: null);

    /// <summary>
    /// As above, with the variables read from <paramref name="environment"/> instead of the process's environment (null: the process's). A server whose settings carry its own
    /// variables announces only where they say, so a second server in the same process (a test suite runs many at once) never announces to the first one's console.
    /// </summary>
    public static IEndpointRouteBuilder AnnounceToConsole(this IEndpointRouteBuilder app, string product, string instanceId, Func<int?> port, IPairedClientStore clients, IPairingCodeStore codes, Func<string, string?>? environment)
    {
        if (ConsoleAnnouncer.FromEnvironment(product, instanceId, port, clients, codes, environment) is not { } announcer) return app;
        var lifetime = app.ServiceProvider.GetRequiredService<IHostApplicationLifetime>();
        // the server's outbound gate, when its host registered one (the outbound: setting)
        var outbound = app.ServiceProvider.GetService<DbDataKit.Outbound.OutboundGate>();
        lifetime.ApplicationStarted.Register(() => _ = announcer.RunAsync(lifetime.ApplicationStopping, outbound));
        return app;
    }
}
