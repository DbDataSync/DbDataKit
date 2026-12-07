using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataKit.Server;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace DbDataKit.Server.Tests;

/// <summary>
/// How long the console keeps asking a paired server for its operations: a server that has not answered once since the console started is asked again every five minutes after the first tries, so
/// it is listed as soon as it is back, without an agent's call. The listing's waits run on a fake clock; the server is a real one that refuses the list until the test lets it answer.
/// </summary>
public sealed class ConsoleServerOperationsListingTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-console-listing-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly FakeTimeProvider clock = new(DateTimeOffset.UtcNow);
    private PairableServer server = null!;
    private WebApplication app = null!;
    private int asked;
    private volatile bool answering;

    public async ValueTask InitializeAsync()
    {
        var add = new Operation<NoteInput, NoteDone>("note", "add", "Adds a note", EffectClass.RepoFilesOnly, (_, _, _) => Task.FromResult(new NoteDone(true)));
        server = await PairableServer.StartAsync(map: (web, _, _) =>
        {
            // the server is down for the console's list until the test lets it answer; every request for the list is counted
            web.Use(async (context, next) =>
            {
                if (context.Request.Path == ServerOperations.Route && HttpMethods.IsGet(context.Request.Method))
                {
                    Interlocked.Increment(ref asked);
                    if (!answering) { context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable; return; }
                }
                await next(context);
            });
            web.MapServerOperations(new OperationCatalog([add]), new OperationPipeline());
        });
        app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"), configure: services =>
        {
            // the listing waits on the fake clock; everything else keeps the real one
            services.Remove(services.Single(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(ConsoleServerOperationsListing)));
            services.AddSingleton<IHostedService>(sp => new ConsoleServerOperationsListing(sp.GetRequiredService<InstanceRegistry>(), sp.GetRequiredService<ConsoleServerOperations>(),
                sp.GetRequiredService<ILogger<ConsoleServerOperationsListing>>(), clock));
        });
        await app.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
        await server.DisposeAsync();
        TestFolders.Delete(directory);
    }

    /// <summary>Moves the fake clock on, a wait at a time, until <paramref name="done"/> holds; fails with <paramref name="what"/> after 30 seconds of real time.</summary>
    private async Task AdvanceUntil(Func<bool> done, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < until, $"{what}; the server was asked {Volatile.Read(ref asked)} time(s).");
            clock.Advance(ConsoleServerOperationsListing.NeverAnsweredWait);
            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task A_server_that_answers_only_after_the_first_tries_is_listed_without_an_agents_call()
    {
        var operations = app.Services.GetRequiredService<ConsoleServerOperations>();
        await app.Services.GetRequiredService<ConsoleInstances>().PairAsync(server.Url, server.NewCodeWith(ServerRole.Admin | ServerRole.Author), "Fake", default);

        // the try when it is paired and one after each of the first waits: six, all refused
        var first = 1 + ConsoleServerOperationsListing.Waits.Count;
        await AdvanceUntil(() => Volatile.Read(ref asked) >= first, $"The server was not asked {first} times");
        Assert.DoesNotContain(operations.Known(), o => o.ToolName == "note_add_on_fake");

        // back after the first tries: the next try, five minutes on, lists it, and nobody called /mcp or talked to an agent
        answering = true;
        await AdvanceUntil(() => operations.Known().Any(o => o.ToolName == "note_add_on_fake"), "The server's operations were not listed after it came back");
        Assert.True(Volatile.Read(ref asked) > first);
    }

    public sealed record NoteInput;

    public sealed record NoteDone(bool Done);
}
