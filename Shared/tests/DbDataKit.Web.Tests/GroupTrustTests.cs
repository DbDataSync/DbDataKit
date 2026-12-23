using DbDataKit.Testing.State;
using DbDataKit.State;
using DbDataKit.State.Tests;
using DbDataKit.Web.Trust;
using Xunit;

namespace DbDataKit.Web.Tests;

/// <summary>
/// A group of instances is one server to its clients, on the <c>trust</c> module and on every engine: two stores on one database stand for two instances,
/// which share one instance id and one set of settings, and two groups in one database keep their own.
/// </summary>
public sealed class GroupTrustTests : IDisposable
{
    private readonly TestStateDatabases _engines = new();
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("module-trust-");
    private readonly StateTestClock _clock = new(DateTimeOffset.Parse("2026-11-06T08:00:00Z"));

    public void Dispose()
    {
        _engines.Dispose();
        _directory.Delete(recursive: true);
    }

    private StateDatabase Open(string engine) => _engines.Create(engine).Open([TrustModule.Module], new StateScope(Group: "main"), time: _clock);

    private string ServerYaml(string instance) => Path.Combine(_directory.FullName, instance, "server.yaml");

    [Fact]
    public void The_module_follows_the_conventions() => Assert.Empty(StateConventions.Violations(TrustModule.Module));

    [Theory]
    [MemberData(nameof(TestEngines.Servers), MemberType = typeof(TestEngines))]
    public void The_group_has_one_instance_id_the_first_instance_s_own(string engine)
    {
        var settings = new GroupSettings(Open(engine));
        var first = ServerIdentity.InstanceId(ServerYaml("a"), "proxy", "dbdatakit-gateway server");

        Assert.Equal(first, GroupIdentity.InstanceId(settings, ServerYaml("a"), "proxy", "dbdatakit-gateway server"));   // a server that becomes a group keeps its id, so its pairings hold
        ServerIdentity.InstanceId(ServerYaml("b"), "proxy", "dbdatakit-gateway server");                                 // b had an id of its own before it joined
        Assert.Equal(first, GroupIdentity.InstanceId(settings, ServerYaml("b"), "proxy", "dbdatakit-gateway server"));
        Assert.NotNull(GroupIdentity.Differs(first, ServerYaml("b")));
        Assert.Null(GroupIdentity.Differs(first, ServerYaml("a")));
    }

    [Theory]
    [MemberData(nameof(TestEngines.Servers), MemberType = typeof(TestEngines))]
    public void A_setting_is_written_once_and_replaced_only_while_it_is_still_the_value_read(string engine)
    {
        var location = _engines.Create(engine);   // two instances: one database
        var (a, b) = (new GroupSettings(location.Open([TrustModule.Module], new StateScope(Group: "main"))), new GroupSettings(location.Open([TrustModule.Module], new StateScope(Group: "main"))));

        Assert.Null(a.Get("certificate"));
        Assert.Equal("one", a.Put("certificate", "one"));
        Assert.Equal("one", b.Put("certificate", "two"));                       // another instance wrote first: its value is the group's
        Assert.Equal("one", b.Put("certificate", "three", expected: "stale"));  // not the value read: nothing changes
        Assert.Equal("three", b.Put("certificate", "three", expected: "one"));
        Assert.Equal("three", a.Get("certificate"));
    }

    [Theory]
    [MemberData(nameof(TestEngines.Servers), MemberType = typeof(TestEngines))]
    public void Two_groups_in_one_database_have_their_own_trust(string engine)
    {
        var location = _engines.Create(engine);
        var main = new GroupSettings(location.Open([TrustModule.Module], new StateScope(Group: "main")));
        var eu = new GroupSettings(location.Open([TrustModule.Module], new StateScope(Group: "eu")));

        main.Put(GroupIdentity.InstanceIdSetting, "runner-main");

        Assert.Equal("runner-main", main.Get(GroupIdentity.InstanceIdSetting));
        Assert.Null(eu.Get(GroupIdentity.InstanceIdSetting));
    }
}
