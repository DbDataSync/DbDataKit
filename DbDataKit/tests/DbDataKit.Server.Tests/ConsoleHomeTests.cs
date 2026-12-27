using DbDataKit.Identity;
using DbDataKit.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The console's identity home against the console's own audit log, which refuses a verb that is not lower case noun.verb: forgetting the Gateway that
/// is the home ends the home and records it, on the run's test engine.
/// </summary>
public sealed class ConsoleHomeTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-home-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication app = null!;

    public async ValueTask InitializeAsync()
    {
        app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { },
            webRoot: Path.Combine(directory, "none"));
        await app.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
        TestFolders.Delete(directory);
    }

    [Fact]
    public async Task Forgetting_the_home_s_Gateway_ends_the_home_and_the_audit_log_takes_the_entry()
    {
        var ct = TestContext.Current.CancellationToken;
        var home = app.Services.GetRequiredService<ConsoleHome>();
        var address = new Uri("https://gateway.example.com:7820");
        await home.UseAsync(new HomeRecord("gateway-1", address, address, null, "client-1"), "a secret", ct);
        Assert.NotNull(home.Record);

        await home.ForgetAsync("gateway-1", ct);

        Assert.Null(home.Record);
        var entries = app.Services.GetRequiredService<AuditLog>().Read(new AuditQuery(Verb: ConsoleHome.SetUpVerb));
        Assert.Contains(entries, r => r.Entry.TargetId == "gateway-1" && r.Entry.Detail!.Contains("forgotten"));
    }
}
