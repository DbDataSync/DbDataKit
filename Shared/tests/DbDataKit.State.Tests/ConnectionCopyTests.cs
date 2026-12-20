using DbDataKit.Testing.State;
using DbDataKit.State.Snapshots;

namespace DbDataKit.State.Tests;

/// <summary>The runner's copies of console connections (<c>runner.connection_copy</c>), on every engine, and the console's <c>bindings</c> module, whose one table is dropped.</summary>
public sealed class ConnectionCopyTests : IDisposable
{
    private readonly TestStateDatabases _engines = new();
    private readonly StateTestClock _clock = new(DateTimeOffset.Parse("2026-11-11T10:00:00Z"));

    public void Dispose() => _engines.Dispose();

    private StateDatabase Open(string engine) => _engines.Create(engine).Open([RunnerModule.Module, BindingPostureModule.Module], StateScope.Standalone, time: _clock);

    [Fact]
    public void The_bindings_module_follows_the_conventions_and_drops_its_one_table()
    {
        Assert.Empty(StateConventions.Violations(BindingPostureModule.Module));
        Assert.Equal((StateScopeKind.Install, "bindings"), (BindingPostureModule.Module.Scope, BindingPostureModule.Module.Name));
        Assert.Empty(StateTableDefinitions.Read(BindingPostureModule.Module));
    }

    [Fact]
    public void The_version_is_the_hash_of_the_text_and_line_endings_and_a_byte_order_mark_do_not_change_it()
    {
        var text = "schema: connection/2\nname: crm\nkind: http\n";
        Assert.Equal(ConnectionCopyVersion.Of(text), ConnectionCopyVersion.Of(text.Replace("\n", "\r\n", StringComparison.Ordinal)));
        Assert.Equal(ConnectionCopyVersion.Of(text), ConnectionCopyVersion.Of("﻿" + text));
        Assert.NotEqual(ConnectionCopyVersion.Of(text), ConnectionCopyVersion.Of(text + "# more\n"));
        Assert.StartsWith("sha256:", ConnectionCopyVersion.Of(text), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public void A_copy_is_put_replaced_read_listed_and_removed(string engine)
    {
        var copies = new ConnectionCopies(Open(engine));
        Assert.Empty(copies.List());
        var first = copies.Put("crm", "http", "name: crm\n", "ada");
        _clock.Advance(TimeSpan.FromMinutes(5));
        var second = copies.Put("crm", "http", "name: crm\n# changed\n", "grace");
        copies.Put("mail", "smtp", "name: mail\n", "ada");

        Assert.NotEqual(first.Version, second.Version);
        var read = copies.Get("crm")!;
        Assert.Equal((second.Version, "http", "grace"), (read.Version, read.Kind, read.SentBy));
        Assert.Equal(second.Definition, read.Definition);
        Assert.Equal(["crm", "mail"], copies.List().Select(c => c.Name));
        Assert.Null(copies.Get("none"));
        Assert.True(copies.Delete("crm"));
        Assert.False(copies.Delete("crm"));
        Assert.Equal(["mail"], copies.List().Select(c => c.Name));
    }
}
