using DbDataKit.Scripting.Tests;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Authoring.Server.Tests;

/// <summary>An action's packages are pinned by the path a Sync script's are: exact versions, the hashes of the downloaded bytes in the lock file, and a package that differs from the draft's lock refused.</summary>
public sealed class ActionPackagesTests : IDisposable
{
    private readonly Feed _feed = new();

    public void Dispose() => _feed.Dispose();

    private const string Code = "#r \"nuget: Acme.Ship, 1.0.0\"\nreturn 1;\n";

    private string LockFile => Path.Combine(_feed.Root, "ship.lock");

    [Fact]
    public void The_packages_are_recorded_by_hash_and_other_bytes_are_refused_naming_the_lock_file()
    {
        _feed.Add("Acme.Ship", "1.0.0", ["lib/net10.0/Acme.Ship.dll"]);
        var packages = new ActionPackages(_feed.Directory);
        Assert.Equal((true, null), packages.Read(Code));
        Assert.Equal((false, null), packages.Read("return 1;\n"));
        Assert.Equal((null, null), packages.Pin("return 1;\n", LockFile, "actions/ship.lock"));

        var first = packages.Pin(Code, LockFile, "actions/ship.lock");
        Assert.Null(first.Problem);
        Assert.Contains("acme.ship/1.0.0", first.Lock);
        File.WriteAllText(LockFile, first.Lock);
        Assert.Equal(first.Lock, packages.Pin(Code, LockFile, "actions/ship.lock").Lock);

        _feed.Add("Acme.Ship", "1.0.0", ["lib/net10.0/Acme.Ship.dll", "lib/net10.0/Extra.dll"]);
        var changed = packages.Pin(Code, LockFile, "actions/ship.lock");
        Assert.Null(changed.Lock);
        Assert.Contains("actions/ship.lock", changed.Problem);
    }

    [Fact]
    public void A_resolve_that_fails_is_logged_with_its_exception()
    {
        var log = new Errors();
        var packages = new ActionPackages(_feed.Directory, log: log);
        Assert.Contains("could not be resolved", packages.Pin(Code, LockFile, "actions/ship.lock").Problem);
        Assert.NotNull(Assert.Single(log.Exceptions));
    }

    private sealed class Errors : ILogger
    {
        public List<Exception?> Exceptions { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Exceptions.Add(exception);
    }

    [Fact]
    public void A_range_and_a_package_the_feed_does_not_hold_are_named()
    {
        var packages = new ActionPackages(_feed.Directory);
        Assert.NotNull(packages.Read("#r \"nuget: Acme.Ship, 1.*\"\nreturn 1;\n").Problem);
        Assert.Contains("could not be resolved", packages.Pin(Code, LockFile, "actions/ship.lock").Problem);
    }
}
