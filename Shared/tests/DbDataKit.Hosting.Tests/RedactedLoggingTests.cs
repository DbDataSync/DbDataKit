using DbDataKit.Secrets;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Hosting.Tests;

public class RedactedLoggingTests
{
    [Fact]
    public async Task A_secret_the_process_resolved_is_hidden_in_a_logged_exception_and_its_inner_exception()
    {
        // a value no other test registers, so the process's redactor holds it only because this test resolved it
        var secret = "canary-" + Guid.NewGuid().ToString("N");
        var resolver = new SecretResolverChain([new EnvSecretProvider(name => name == "DBDATAKIT_SECRET_TEST_LOGIN" ? secret : null)]);
        Assert.Equal(secret, (await resolver.ResolveAsync(SecretRef.Parse("env:DBDATAKIT_SECRET_TEST_LOGIN"))).RevealString());

        var lines = new Capture();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(lines);
        builder.UseDbDataHost(o => { o.Product = "TestProduct"; o.Version = "1.2.3"; o.ModeOverride = HostMode.Console; }, args: []);
        await using var app = builder.Build();

        var failure = new InvalidOperationException($"The login {secret} was refused.", new IOException($"connect failed: Password={secret};"));
        app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Test").LogError(failure, "The read with {Login} failed.", secret);

        var line = Assert.Single(lines.Lines);
        Assert.DoesNotContain(secret, line, StringComparison.Ordinal);
        Assert.Contains("The read with *** failed.", line, StringComparison.Ordinal);
        Assert.Contains("The login *** was refused.", line, StringComparison.Ordinal);
        // the inner exception is in the line too, redacted, with the exception's type
        Assert.Contains("connect failed: Password=***;", line, StringComparison.Ordinal);
        Assert.Contains(nameof(InvalidOperationException), line, StringComparison.Ordinal);
        Assert.Same(Redactor.Process, app.Services.GetRequiredService<IRedactor>());
    }

    [Fact]
    public void A_line_without_a_secret_keeps_its_exception_and_its_state()
    {
        var lines = new Capture();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(lines);
        builder.UseDbDataHost(o => { o.Product = "TestProduct"; o.Version = "1.2.3"; o.ModeOverride = HostMode.Console; }, args: []);
        using var services = builder.Services.BuildServiceProvider();

        var failure = new InvalidOperationException("nothing secret here");
        services.GetRequiredService<ILoggerFactory>().CreateLogger("Test").LogWarning(failure, "Plain {Word}.", "text");

        Assert.Equal("Plain text. " + failure, Assert.Single(lines.Lines));
        Assert.Same(failure, Assert.Single(lines.Exceptions));
    }

    private sealed class Capture : ILoggerProvider, ILogger
    {
        public List<string> Lines { get; } = [];
        public List<Exception?> Exceptions { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Lines)
            {
                Lines.Add(formatter(state, exception) + (exception is null ? "" : " " + exception));
                Exceptions.Add(exception);
            }
        }
    }
}
