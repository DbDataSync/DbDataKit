using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Systemd;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using DbDataKit.Outbound;

namespace DbDataKit.Hosting;

public static class DbDataHostExtensions
{
    /// <summary>The Windows event log's logging provider, by the name logging rules match (its type is Windows-only).</summary>
    public const string EventLogProvider = "Microsoft.Extensions.Logging.EventLog.EventLogLoggerProvider";

    /// <summary>
    /// Standard host wiring: console vs Windows service vs systemd, drain on stop, request limits, health/version
    /// state. Returns the chosen mode. Call <see cref="UseDbDataPipeline"/> and <see cref="MapDbDataEndpoints"/> on the app.
    /// </summary>
    public static HostMode UseDbDataHost(this WebApplicationBuilder builder, Action<DbDataHostOptions> configure, string[]? args = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new DbDataHostOptions();
        configure(options);
        options.Validate();

        var mode = options.ModeOverride ?? DetectMode(args);

        var services = builder.Services;
        services.AddSingleton(options);
        // one redactor for the process: the secret resolvers register every value with it, and every log line of the host passes through it
        services.TryAddSingleton(DbDataKit.Secrets.Redactor.Process);
        services.TryAddSingleton<DbDataKit.Secrets.IRedactor>(DbDataKit.Secrets.Redactor.Process);
        RedactedLogging.Add(services, DbDataKit.Secrets.Redactor.Process);
        // the loggers made before the host: what they held and everything after goes through the host's factory once it is made
        if (options.EarlyLoggers is { } early)
        {
            var made = services.Last(d => d.ServiceType == typeof(ILoggerFactory));
            services.Remove(made);
            services.AddSingleton<ILoggerFactory>(sp => early.Attach(RedactedLogging.Create(sp, made)));
        }
        // the service's log in its data folder: every entry at the level its settings name or an administrator set, and the detail of every failure, which failure show reads
        if (options.LogFolder is { } logFolder)
        {
            services.AddSingleton(sp => DbDataKit.Logs.LogBook.Open(logFolder, options.Logs, sp.GetRequiredService<DbDataKit.Secrets.IRedactor>(), sp.GetService<TimeProvider>()));
            services.TryAddSingleton<DbDataKit.Failures.IFailureDetails>(sp => sp.GetRequiredService<DbDataKit.Logs.LogBook>());
            services.AddSingleton<ILoggerProvider>(sp => new DbDataKit.Logs.LogBookProvider(sp.GetRequiredService<DbDataKit.Logs.LogBook>(), sp.GetService<TimeProvider>()));
            // the log's levels decide what every provider writes, and a level an administrator sets while the service runs takes effect at once
            services.AddSingleton<Microsoft.Extensions.Options.IPostConfigureOptions<LoggerFilterOptions>>(sp => new ServiceLogLevels(sp.GetRequiredService<DbDataKit.Logs.LogBook>().Levels));
        }
        // the outbound list: the gate every connection of the service's own code goes through; the telemetry endpoint is on it without being listed
        if (options.Outbound is { } outbound)
        {
            services.AddSingleton(outbound);
            if (options.Telemetry.ExportEndpoint() is { } telemetryEndpoint) outbound.Add(OutboundReasons.Telemetry, telemetryEndpoint);
        }

        // off (the default) registers nothing: no provider, no exporter, no listener (plan 22a GP28)
        DbDataKit.Telemetry.SuiteTelemetry.Add(services, options.Telemetry, options.Product, options.Version,
            exportHandler: options.Outbound is not { } gate ? null : _ => gate.CreateHttpHandler(OutboundReasons.TelemetryOperation));
        services.AddSingleton<IDrainCoordinator, DrainCoordinator>();
        services.AddHostedService<DrainOnStopService>();
        services.Configure<HostOptions>(h => h.ShutdownTimeout = options.DrainTimeout + TimeSpan.FromSeconds(15));
        services.AddRequestTimeouts(o => o.DefaultPolicy = new Microsoft.AspNetCore.Http.Timeouts.RequestTimeoutPolicy { Timeout = options.Limits.RequestTimeout });

        if (options.ForwardedHeaders.Enabled)
        {
            services.Configure<ForwardedHeadersOptions>(o => ApplyForwardedHeaders(options.ForwardedHeaders, o));
        }

        switch (mode)
        {
            case HostMode.WindowsService:
                services.AddWindowsService(o => o.ServiceName = options.ServiceName ?? options.Product);
                // The Application event log gets warnings and errors only, as the default host gives it; the slim builders every service uses
                // add no such filter, so each request's information lines would otherwise fill the log.
                services.Configure<LoggerFilterOptions>(o => o.Rules.Add(new LoggerFilterRule(EventLogProvider, null, null, (_, _, level) => level >= LogLevel.Warning)));
                break;
            case HostMode.Systemd:
                services.AddSystemd();
                break;
        }

        builder.WebHost.ConfigureKestrel(k =>
        {
            var l = k.Limits;
            l.MaxRequestBodySize = options.Limits.MaxRequestBodyBytes;
            l.RequestHeadersTimeout = options.Limits.RequestHeadersTimeout;
            l.KeepAliveTimeout = options.Limits.KeepAliveTimeout;
            l.MaxConcurrentConnections = options.Limits.MaxConcurrentRequests * 4;
        });

        return mode;
    }

    /// <summary>How this process runs: as a Windows service, as a systemd unit, or from a shell (<c>--console</c> always means a shell). The same answer <see cref="UseDbDataHost"/> acts on.</summary>
    public static HostMode DetectMode(string[]? args = null) => HostModeDetector.Detect(
        args ?? Environment.GetCommandLineArgs().Skip(1).ToArray(),
        OperatingSystem.IsWindows() && WindowsServiceHelpers.IsWindowsService(),
        SystemdHelpers.IsSystemdService());

    /// <summary>The service manager this process runs under, as a sentence names it (<c>a Windows service</c>, <c>a systemd unit</c>), or null when it runs from a shell.</summary>
    public static string? ServiceManager(string[]? args = null) => DetectMode(args) switch
    {
        HostMode.WindowsService => "a Windows service",
        HostMode.Systemd => "a systemd unit",
        _ => null,
    };

    /// <summary>The failure detail of a request that ends in an exception (<see cref="FailureDetailMiddleware"/>), the Windows front's header (<see cref="HostFront"/>), forwarded headers (only if configured), request timeouts, concurrency limit, drain.</summary>
    public static IApplicationBuilder UseDbDataPipeline(this IApplicationBuilder app)
    {
        var options = app.ApplicationServices.GetRequiredService<DbDataHostOptions>();
        // first, so a failure anywhere after it is kept with an id and answered with the classified words
        app.UseMiddleware<FailureDetailMiddleware>();
        app.UseHostFront();
        if (options.Telemetry.Enabled) DbDataKit.Telemetry.RequestTelemetry.UseRequestTelemetry(app, options.Product);
        if (options.ForwardedHeaders.Enabled)
        {
            app.UseForwardedHeaders();
        }

        app.UseRequestTimeouts();
        app.UseMiddleware<ConcurrencyLimitMiddleware>();
        app.UseMiddleware<DrainMiddleware>();
        return app;
    }

    /// <summary>Maps <c>/health/live</c>, <c>/health</c>, <c>/health/ready</c> and <c>/version</c>. They answer without a token or a session, whatever policy the host closes everything else with.</summary>
    public static IEndpointRouteBuilder MapDbDataEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/health/live", () => Results.Json(new { live = true })).DisableRequestTimeout().AllowAnonymous();

        endpoints.MapGet("/health", async (HttpContext ctx) =>
        {
            var report = await Evaluate(ctx);
            return Results.Json(report, statusCode: report.Ready ? 200 : 503);
        }).AllowAnonymous();

        endpoints.MapGet("/health/ready", async (HttpContext ctx) =>
        {
            var report = await Evaluate(ctx);
            return Results.Json(report, statusCode: report.Ready ? 200 : 503);
        }).AllowAnonymous();

        endpoints.MapGet("/version", async (HttpContext ctx) =>
        {
            var report = await Evaluate(ctx);
            var info = ctx.RequestServices.GetRequiredService<DbDataHostOptions>().ToVersionInfo(report.Ready);
            return Results.Json(info);
        }).AllowAnonymous();

        return endpoints;
    }

    public static void ApplyForwardedHeaders(ForwardedHeadersPolicy policy, ForwardedHeadersOptions target)
    {
        target.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        target.ForwardLimit = policy.ForwardLimit;
        target.KnownProxies.Clear();
        target.KnownIPNetworks.Clear();
        foreach (var p in policy.TrustedProxies) target.KnownProxies.Add(p);
        foreach (var (prefix, len) in policy.TrustedNetworks) target.KnownIPNetworks.Add(new System.Net.IPNetwork(prefix, len));
    }

    private static Task<HealthReport> Evaluate(HttpContext ctx) =>
        HealthEvaluator.EvaluateAsync(
            ctx.RequestServices.GetServices<IReadinessProbe>(),
            ctx.RequestServices.GetRequiredService<IDrainCoordinator>(),
            ctx.RequestAborted);

    private sealed class DrainOnStopService(
        IHostApplicationLifetime lifetime, IDrainCoordinator drain, DbDataHostOptions options) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            // ApplicationStopping fires before Kestrel stops accepting; blocking here is intentional and bounded.
            lifetime.ApplicationStopping.Register(() =>
                drain.DrainAsync(options.DrainTimeout).GetAwaiter().GetResult());
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
