using System.Net;
using System.Text;
using DbDataKit.Hosting;
using DbDataKit.Update.Detect;
using DbDataKit.Update.Service;

namespace DbDataKit.Upgrade.Tests;

/// <summary>
/// A "service" for the helper to stop and start: while it runs it answers <c>/version</c> on a loopback port with what its program folder's
/// <c>version.txt</c> says, and not ready when the folder holds a file <c>broken</c>. Its first open takes a port from
/// <see cref="DbDataKit.Testing.TestPorts.StartHttpListener"/> (a new one when another program took it first); every later open is the same service
/// started again, so it listens on that port again.
/// </summary>
public sealed class FakeUnit(string programDirectory) : IServiceControl, IDisposable
{
    private HttpListener? _listener;
    private int? _port;
    public List<string> Calls { get; } = [];

    /// <summary>The port the unit listens on, known once it has been opened.</summary>
    public int Port => _port ?? throw new InvalidOperationException("The unit has not been opened yet.");

    public Task<bool> IsRunningAsync(CancellationToken ct) => Task.FromResult(_listener is not null);

    public Task StopAsync(TimeSpan timeout, CancellationToken ct)
    {
        Calls.Add("stop");
        Close();
        return Task.CompletedTask;
    }

    public Task StartAsync(CancellationToken ct)
    {
        Calls.Add("start");
        Open();
        return Task.CompletedTask;
    }

    public void Open()
    {
        var version = File.ReadAllText(Path.Combine(programDirectory, "version.txt")).Trim();
        var ready = !File.Exists(Path.Combine(programDirectory, "broken"));
        var listener = _port is { } port ? Reopen(port) : First();
        _listener = listener;
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                try
                {
                    var context = await listener.GetContextAsync();
                    var body = Encoding.UTF8.GetBytes($"{{\"product\":\"dbdatatest\",\"version\":\"{version}\",\"ready\":{(ready ? "true" : "false")}}}");
                    context.Response.ContentType = "application/json";
                    await context.Response.OutputStream.WriteAsync(body);
                    context.Response.Close();
                }
                catch (Exception) { break; }
            }
        });
    }

    private HttpListener First()
    {
        var (listener, port) = DbDataKit.Testing.TestPorts.StartHttpListener(p => $"http://127.0.0.1:{p}/");
        _port = port;
        return listener;
    }

    /// <summary>
    /// Listens on the unit's port again. Another test process may be probing that port for a moment (its own <c>TestPorts.Free</c> binds and lets go
    /// of a port to see it is free), so a refused bind is tried again for up to two seconds before it fails the test.
    /// </summary>
    private static HttpListener Reopen(int port)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        while (true)
        {
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            try
            {
                listener.Start();
                return listener;
            }
            catch (HttpListenerException) when (DateTime.UtcNow < until)
            {
                listener.Close();
                Thread.Sleep(50);
            }
        }
    }

    private void Close()
    {
        try { _listener?.Stop(); _listener?.Close(); } catch (ObjectDisposedException) { }
        _listener = null;
    }

    public void Dispose() => Close();
}

/// <summary>Runs the helper in this process, as the real launcher starts it as another one.</summary>
public sealed class InProcessLauncher(IServiceControl unit, TimeSpan interval) : IUpgradeLauncher
{
    public Task? Running { get; private set; }

    public Task LaunchAsync(HelperInvocation invocation, CancellationToken ct)
    {
        Running = Task.Run(() => UpgradeHelperHost.RunAsync(invocation, unit, new VersionHealthProbe(interval)));
        return Task.CompletedTask;
    }
}

/// <summary>A machine: a program folder at the old version, running; a mirror folder with the releases.</summary>
public sealed class Machine : MirrorFolder
{
    public const string Old = "2026.11.1.1000";

    public string Program => Path.Combine(Root, "app");
    public int Port => Unit.Port;
    public FakeUnit Unit { get; }
    public DrainCoordinator Drain { get; } = new();
    public InProcessLauncher Launcher { get; }
    public UpgradeService Service { get; private set; } = null!;

    public Machine()
    {
        Directory.CreateDirectory(Program);
        File.WriteAllText(Path.Combine(Program, "version.txt"), Old);
        Unit = new FakeUnit(Program);
        Unit.Open();
        Launcher = new InProcessLauncher(Unit, TimeSpan.FromMilliseconds(100));
    }

    public UpgradeService Create(Func<IReadOnlyList<PeerGeneration>>? peers = null, InstallEnvironment? environment = null, TimeSpan? drain = null, string? mirror = null)
    {
        var settings = new UpgradeFeedSettings { Mirror = mirror ?? Mirror };
        Service = new UpgradeService(new UpgradeOptions
        {
            Product = Product, Version = Old, ProgramDirectory = Program, ServiceName = "dbdatatest", HealthUrl = new Uri($"http://127.0.0.1:{Port}/version"),
            HealthTimeout = TimeSpan.FromSeconds(4), DrainTimeout = drain ?? TimeSpan.FromSeconds(5), Peers = peers ?? (() => []),
            Environment = environment ?? new InstallEnvironment("/opt/dbdatatest/dbdatatest", "/opt/dbdatatest/", new Dictionary<string, string?>()),
        }, ReleaseFeed.Create(settings), Drain, Launcher);
        return Service;
    }

    public async Task<string> ServedVersionAsync()
    {
        using var http = new HttpClient();
        var body = await http.GetStringAsync($"http://127.0.0.1:{Port}/version");
        return System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("version").GetString()!;
    }

    public override void Dispose()
    {
        Unit.Dispose();
        base.Dispose();
    }
}
