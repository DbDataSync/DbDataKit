using System.Runtime.Versioning;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.EventLog;
using Microsoft.Extensions.Options;

namespace DbDataHost;

/// <summary>
/// <c>dbdatakit serve</c> started by the Windows service manager as the service DbDataKit: the same command, hosted so the service manager can stop
/// it. What the command prints goes to the Application event log under the source DbDataKit, which the install registers. A stop asks the service
/// manager for the time the VM's shutdown takes, so the VM is shut down before the service ends.
/// Design: docs/host-service.md#on-windows-in-the-vm-keepers-vm
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsServiceHost
{
    // the longest a stop of the service takes: the VM's shutdown, bounded by the host, and the front's stop
    private static readonly TimeSpan StopTime = TimeSpan.FromMinutes(4);

    public static async Task<int> RunAsync(string[] args)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddWindowsService(options => options.ServiceName = HostProgram.WindowsServiceName);
        builder.Services.AddSingleton<IHostLifetime, Lifetime>();
        builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = StopTime);
        builder.Services.Configure<EventLogSettings>(settings => settings.SourceName = HostProgram.WindowsServiceName);
        // the event log is the service's one record of what it did, so it takes what the host reports, not only its warnings and errors
        builder.Logging.AddFilter<EventLogLoggerProvider>(null, LogLevel.Information);
        builder.Services.AddHostedService(services => new Command(args, services.GetRequiredService<ILoggerFactory>(), services.GetRequiredService<IHostApplicationLifetime>()));
        using var host = builder.Build();
        await host.RunAsync();
        return Environment.ExitCode;
    }

    /// <summary>The service's lifetime, which asks the service manager for the time a stop takes before it stops the host.</summary>
    private sealed class Lifetime(IHostEnvironment environment, IHostApplicationLifetime life, ILoggerFactory logging, IOptions<HostOptions> options,
        IOptions<WindowsServiceLifetimeOptions> service) : WindowsServiceLifetime(environment, life, logging, options, service)
    {
        protected override void OnStop()
        {
            RequestAdditionalTime(StopTime);
            // the exit code the service manager sees: a command that ended with an error ends the service with it, so the manager's restarts apply
            ExitCode = Environment.ExitCode;
            base.OnStop();
        }

        protected override void OnShutdown()
        {
            RequestAdditionalTime(StopTime);
            base.OnShutdown();
        }
    }

    private sealed class Command(string[] args, ILoggerFactory logging, IHostApplicationLifetime life) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var log = logging.CreateLogger("dbdatakit");
            var code = await ServiceCommand.Run(() => HostProgram.RunAsync(args, new LogWriter(log, LogLevel.Information), new LogWriter(log, LogLevel.Error), stoppingToken, logging), log);
            // a host that could not start ends the service with an error, so the service manager's restarts apply
            Environment.ExitCode = code;
            life.StopApplication();
        }
    }

    /// <summary>Writes each line to a log at one level.</summary>
    private sealed class LogWriter(ILogger log, LogLevel level) : TextWriter
    {
        private readonly StringBuilder line = new();

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            if (value == '\n') Flush();
            else if (value != '\r') line.Append(value);
        }

        public override void WriteLine(string? value)
        {
            line.Append(value);
            Flush();
        }

        public override Task WriteLineAsync(string? value)
        {
            WriteLine(value);
            return Task.CompletedTask;
        }

        public override void Flush()
        {
            if (line.Length == 0) return;
            log.Log(level, "{Line}", line.ToString());
            line.Clear();
        }
    }
}
