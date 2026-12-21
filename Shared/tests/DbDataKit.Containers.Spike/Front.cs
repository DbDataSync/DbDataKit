using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.HttpSys;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;
using Yarp.ReverseProxy.Transforms;

namespace DbDataKit.Containers.Spike;

/// <summary>
/// The spike's service as one ASP.NET Core host on HTTP.sys, the Windows front a host service would serve:
/// <list type="bullet">
/// <item>it answers on every address of the machine (<c>http://+:&lt;front&gt;/</c>, and with the certificate bound to the HTTPS port,
/// <c>https://+:&lt;front tls&gt;/</c>, where HTTP/2 is offered), and signs a person in with Windows (Negotiate, and NTLM where the client falls back
/// to it) on the routes that ask for it;</item>
/// <item>it forwards <c>/svc-a/…</c> (anonymous) and <c>/svc-a-auth/…</c> (signed in) to the first service container's published HTTP port, and
/// gRPC (<c>/spike.Stream/…</c>) to its HTTP/2 port, over the host's loopback, with the signed header (<see cref="FrontHeader"/>) naming the
/// client's address and, after a sign-in, the person and their SIDs; any such header a client sent is dropped;</item>
/// <item><c>/front/whoami</c> shows what the front itself saw of a signed-in person;</item>
/// <item>the control endpoints (<see cref="Control"/>) answer on <c>http://localhost:&lt;control&gt;/spike-control/</c> only, to a caller on this
/// machine that holds the control token.</item>
/// </list>
/// HTTP.sys needs a URL reservation for the service's account on each prefix and the certificate bound to the HTTPS port; spike.ps1 install makes
/// both.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public static class Front
{
    public const string ServiceName = "DbDataKitSpike";

    /// <summary>Closes the front's connections to the containers' published ports; set once the front is built.</summary>
    public static Action? Drain { get; private set; }

    public static WebApplication Build(SpikeSettings settings, bool asService)
    {
        var key = FrontKey(settings);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        if (asService) builder.Host.UseWindowsService(options => options.ServiceName = ServiceName);
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new FileLoggerProvider(settings.Logs));
        if (!asService) builder.Logging.AddSimpleConsole();
        builder.Logging.SetMinimumLevel(LogLevel.Information);
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Logging.AddFilter("Yarp", LogLevel.Warning);
        var ports = settings.Ports;
        builder.WebHost.UseHttpSys(options =>
        {
            options.Authentication.Schemes = Microsoft.AspNetCore.Server.HttpSys.AuthenticationSchemes.Negotiate | Microsoft.AspNetCore.Server.HttpSys.AuthenticationSchemes.NTLM;
            options.Authentication.AllowAnonymous = true;
            options.UrlPrefixes.Add($"http://+:{ports.FrontHttp}/");
            options.UrlPrefixes.Add($"https://+:{ports.FrontHttps}/");
            options.UrlPrefixes.Add($"http://localhost:{ports.Control}/");
            options.MaxRequestBodySize = null;
        });
        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton<SpikeSession>();
        builder.Services.AddHostedService(services => services.GetRequiredService<SpikeSession>());
        builder.Services.AddSingleton<HostLoopbackListener>();
        builder.Services.AddHostedService(services => services.GetRequiredService<HostLoopbackListener>());
        builder.Services.AddHostedService<Soak>();
        builder.Services.AddSingleton<Checks>();
        builder.Services.AddSingleton<Control>();
        builder.Services.AddAuthentication(HttpSysDefaults.AuthenticationScheme);
        builder.Services.AddAuthorization();
        builder.Services.AddReverseProxy()
            .LoadFromMemory(Routes(), Clusters(ports))
            .AddTransforms(transforms => transforms.AddRequestTransform(context =>
            {
                context.ProxyRequest.Headers.Remove(FrontHeader.Name);
                context.ProxyRequest.Headers.TryAddWithoutValidation(FrontHeader.Name, FrontHeader.Sign(Claims(context.HttpContext), key));
                return ValueTask.CompletedTask;
            }));

        var app = builder.Build();
        var control = app.Services.GetRequiredService<Control>();
        app.Use(async (context, next) =>
        {
            // The control endpoints answer on the control port only, and nothing else does.
            var onControlPort = context.Connection.LocalPort == ports.Control;
            if (onControlPort != context.Request.Path.StartsWithSegments(Control.Prefix))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            if (onControlPort && control.Refusal(context) is { } refusal)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsync(refusal);
                return;
            }
            await next();
        });
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/front/health", () => "the spike's front answers");
        app.MapGet("/front/whoami", (HttpContext context) => Results.Text(WhoAmI(context).ToJsonString(SpikeSettings.Json), "application/json"))
            .RequireAuthorization();
        control.Map(app);
        app.MapReverseProxy();
        // draining the front's connections to the published ports: the proxy's configuration is emptied, which makes it close its upstream clients
        var proxyConfig = app.Services.GetRequiredService<Yarp.ReverseProxy.Configuration.InMemoryConfigProvider>();
        Drain = () => proxyConfig.Update([], []);
        return app;
    }

    private static RouteConfig[] Routes() =>
    [
        new RouteConfig { RouteId = "svc-a", ClusterId = "svc-a", Match = new RouteMatch { Path = "/svc-a/{**rest}" } }.WithTransformPathRemovePrefix("/svc-a"),
        new RouteConfig { RouteId = "svc-a-auth", ClusterId = "svc-a", AuthorizationPolicy = "default", Match = new RouteMatch { Path = "/svc-a-auth/{**rest}" } }
            .WithTransformPathRemovePrefix("/svc-a-auth"),
        new RouteConfig { RouteId = "grpc", ClusterId = "svc-a-h2c", Match = new RouteMatch { Path = "/spike.Stream/{**rest}" } },
    ];

    private static ClusterConfig[] Clusters(SpikePorts ports) =>
    [
        new ClusterConfig
        {
            ClusterId = "svc-a",
            Destinations = new Dictionary<string, DestinationConfig> { ["container"] = new() { Address = $"http://127.0.0.1:{ports.ServiceAHttp}/" } },
            HttpRequest = new ForwarderRequestConfig { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact },
        },
        new ClusterConfig
        {
            ClusterId = "svc-a-h2c",
            Destinations = new Dictionary<string, DestinationConfig> { ["container"] = new() { Address = $"http://127.0.0.1:{ports.ServiceAH2c}/" } },
            // HTTP/2 without TLS needs the version given exactly (prior knowledge), as gRPC to a container on loopback does
            HttpRequest = new ForwarderRequestConfig { Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact },
        },
    ];

    /// <summary>
    /// The key the front signs its header with, made once and kept in <c>config\front.key</c>; each service container reads a copy from its own
    /// configuration folder (<c>/config/front.key</c>).
    /// </summary>
    public static byte[] FrontKey(SpikeSettings settings)
    {
        var file = Path.Combine(settings.ConfigFolder, "front.key");
        Directory.CreateDirectory(settings.ConfigFolder);
        if (!File.Exists(file)) File.WriteAllText(file, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        var text = File.ReadAllText(file).Trim();
        foreach (var service in new[] { "svc-a", "svc-b" })
        {
            var folder = Path.Combine(settings.ConfigFolder, service);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "front.key"), text);
        }
        return Convert.FromBase64String(text);
    }

    private static FrontClaims Claims(HttpContext context)
    {
        var identity = context.User.Identity as WindowsIdentity;
        var signedIn = identity is { IsAuthenticated: true };
        var sids = new List<string>();
        if (signedIn)
        {
            if (identity!.User is { } user) sids.Add(user.Value);
            sids.AddRange(identity.Groups?.Select(g => g.Value) ?? []);
        }
        return new FrontClaims(
            context.Connection.RemoteIpAddress?.ToString() ?? "",
            context.Connection.RemotePort,
            signedIn ? UserPrincipalName(identity!) ?? identity!.Name : null,
            signedIn ? identity!.AuthenticationType : null,
            sids.ToArray(),
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            context.Request.Host.ToString());
    }

    private static JsonObject WhoAmI(HttpContext context)
    {
        var identity = context.User.Identity as WindowsIdentity;
        return new JsonObject
        {
            ["name"] = identity?.Name,
            ["userPrincipalName"] = identity is null ? null : UserPrincipalName(identity),
            ["authenticationType"] = identity?.AuthenticationType,
            ["impersonationLevel"] = identity?.ImpersonationLevel.ToString(),
            ["sidCount"] = (identity?.Groups?.Count ?? 0) + (identity?.User is null ? 0 : 1),
            ["client"] = $"{context.Connection.RemoteIpAddress}:{context.Connection.RemotePort}",
            ["protocol"] = context.Request.Protocol,
            ["scheme"] = context.Request.Scheme,
        };
    }

    [DllImport("secur32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetUserNameExW(int nameFormat, StringBuilder name, ref uint size);

    private const int NameUserPrincipal = 8;

    /// <summary>The person's user principal name, asked of Windows as that person; a local account has none, and the caller uses DOMAIN\name.</summary>
    private static string? UserPrincipalName(WindowsIdentity identity)
    {
        try
        {
            return WindowsIdentity.RunImpersonated(identity.AccessToken, () =>
            {
                var name = new StringBuilder(1024);
                var size = (uint)name.Capacity;
                return GetUserNameExW(NameUserPrincipal, name, ref size) ? name.ToString() : null;
            });
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {
            return null;
        }
    }
}

/// <summary>A logger that appends every line to <c>logs\service.log</c>, which <c>spike.ps1 collect</c> takes into the results.</summary>
public sealed class FileLoggerProvider(string folder) : ILoggerProvider
{
    private readonly object gate = new();

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose()
    {
    }

    private void Write(string line)
    {
        lock (gate)
        {
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "service.log"), line + Environment.NewLine);
        }
    }

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            provider.Write($"{DateTimeOffset.UtcNow:O} {logLevel} {category}: {formatter(state, exception)}{(exception is null ? "" : " | " + exception.ToString().ReplaceLineEndings(" | "))}");
        }
    }
}
