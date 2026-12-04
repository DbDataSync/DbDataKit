using System.Runtime.Versioning;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.EventLog;

namespace DbDataSandbox.Windows;

/// <summary>
/// <c>dbdatakit-sandbox serve</c> started by the Windows service manager: the same command, hosted so the service manager can stop it. What the
/// command would print goes to the service's log (the Application event log, source <c>dbdatakit-sandbox</c>), so a launcher that cannot start says why there.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal static class WindowsServiceHost
{
    public static async Task<int> RunAsync(string[] args)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddWindowsService(options => options.ServiceName = WindowsLauncher.ServiceName);
        // the source `install` registered, named here so it does not depend on the name of the program the service starts
        builder.Services.Configure<EventLogSettings>(settings => settings.SourceName = WindowsLauncher.EventLogSource);
        builder.Services.AddHostedService(services => new Command(args, services.GetRequiredService<ILoggerFactory>(), services.GetRequiredService<IHostApplicationLifetime>()));
        using var host = builder.Build();
        await host.RunAsync();
        return Environment.ExitCode;
    }

    private sealed class Command(string[] args, ILoggerFactory logging, IHostApplicationLifetime life) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var log = logging.CreateLogger("dbdatakit-sandbox");
            var code = await SandboxProgram.RunAsync(args, new LogWriter(log, LogLevel.Information), new LogWriter(log, LogLevel.Error), stoppingToken, logging);
            // a launcher that could not start ends the service with an error, so the service manager's restarts apply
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
