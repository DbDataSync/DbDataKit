using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using DbDataKit.Web.Trust;
using ServerJoinRequest = DbDataKit.Web.Trust.JoinRequest;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The console's groups during a join: one key per group, kept by the group's instance id and the same at every join; the key an instance sends kept only when the console holds none; a join
/// refused, with the console's copy unchanged, when the copy does not open the group's check value or the instance holds another key; the first Gateway's listen settings handed to a further instance only; a token for a named group refused for an instance of another
/// state database, and for an instance known under another group.
/// </summary>
public sealed class ConsoleJoinGroupsTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-console-groups-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ConsoleJoinGroups groups;
    private readonly EncryptedFileSecretStore store;

    public ConsoleJoinGroupsTests()
    {
        Directory.CreateDirectory(directory);
        store = new EncryptedFileSecretStore(SecretKeys.StoreDirectory(directory), SecretKeys.Open(directory, new SecretKeyOptions(), null, null));
        groups = new ConsoleJoinGroups(TestConsole.StateOf(directory), store);
    }

    public void Dispose()
    {
        TestFolders.Delete(directory);
    }

    private static readonly Dictionary<string, string[]> First = new() { ["flightsql.listen"] = ["https://0.0.0.0:7821"], ["public.listen"] = ["https://0.0.0.0:7820"] };

    private static ServerJoinRequest Request(string product, string instance, string address, string? groupKey = null, Dictionary<string, string[]>? listeners = null, string? check = null) =>
        new("join", "verifier", "proof", product, null, instance, null, address, new string('a', 64), "key", Listeners: listeners, GroupKey: groupKey, GroupCheck: check);

    /// <summary>A group's check value as a group key writes it: the known text encrypted with <paramref name="key"/>.</summary>
    private static string CheckOf(string key) => Convert.ToBase64String(GroupCipher.Protect(GroupCipher.Parse(key), "the group's check text"u8.ToArray()));

    private async Task<string?> KeptAsync(string group)
    {
        using var kept = await store.TryResolveAsync(ConsoleGroupKeys.NameFor(group).ToRef());
        return kept?.RevealString();
    }

    private static JoinTokenRecord Token(string product, string? group) =>
        JoinTokens.Mint(new JoinScope(product, ServerRole.Admin, group), "user-7").Record;

    private static JoinedServer Joined(ServerJoinRequest request, string? group) =>
        new(request.InstanceId!, request.InstanceId!, request.Product!, new Uri(request.Address!), request.CertificateFingerprint!, [], ServerRole.Admin, group, "jt-1", "user-7", DateTimeOffset.UtcNow)
        { Listeners = request.Listeners, TrustDomain = DbDataKit.Trust.LocalSuiteIssuer.TestDomain };

    private async Task<JoinGroupHandover> JoinAsync(ServerJoinRequest request, string? group)
    {
        var decision = await groups.PrepareAsync(request, Token(request.Product!, group), default);
        Assert.False(decision.Refused, decision.Told);
        groups.Record(Joined(request, group));
        return decision.Handover!;
    }

    [Fact]
    public async Task Every_instance_of_a_group_gets_the_one_key_and_a_further_gateway_the_first_ones_ports()
    {
        var first = await JoinAsync(Request("gateway", "gateway-1", "https://gw-a:7822", listeners: First), "sales");
        Assert.NotNull(first.GroupKey);
        Assert.Null(first.Listeners);
        using (var kept = await store.TryResolveAsync(ConsoleGroupKeys.NameFor("gateway-1").ToRef())) Assert.Equal(first.GroupKey, kept!.RevealString());

        var further = await JoinAsync(Request("gateway", "gateway-1", "https://gw-b:7822", listeners: new() { ["flightsql.listen"] = ["https://0.0.0.0:7831"] }), "sales");
        Assert.Equal(first.GroupKey, further.GroupKey);
        Assert.Equal(["https://0.0.0.0:7821"], further.Listeners!["flightsql.listen"]);

        // the first instance joining again from its address keeps its own ports
        Assert.Null((await JoinAsync(Request("gateway", "gateway-1", "https://gw-a:7822", listeners: First), "sales")).Listeners);
        // a Runner group has its own key and no ports
        var runner = await JoinAsync(Request("runner", "runner-1", "https://rn-a:7840"), "night");
        Assert.NotEqual(first.GroupKey, runner.GroupKey);
        Assert.Null((await JoinAsync(Request("runner", "runner-1", "https://rn-b:7840"), "night")).Listeners);
        // a Workspace keeps no group key
        Assert.Null((await JoinAsync(Request("workspace", "workspace-1", "https://ws:7860"), null)).GroupKey);
    }

    [Fact]
    public async Task The_key_a_group_already_holds_is_kept_when_the_console_has_none()
    {
        var held = GroupCipher.NewKey();
        Assert.Equal(held, (await JoinAsync(Request("gateway", "gateway-2", "https://gw:7822", groupKey: held), null)).GroupKey);
        // an instance that joins without a key is handed the console's
        Assert.Equal(held, (await JoinAsync(Request("gateway", "gateway-2", "https://gw-b:7822"), null)).GroupKey);
    }

    [Fact]
    public async Task A_console_copy_that_does_not_open_the_group_state_refuses_a_new_instance_and_stays_unchanged()
    {
        // the console holds a copy for the group (a restore of an older console volume), and the group's state was written with another key
        var copy = (await JoinAsync(Request("runner", "runner-9", "https://rn-a:7840"), "night")).GroupKey!;
        var groups = GroupCipher.NewKey();
        var refused = await this.groups.PrepareAsync(Request("runner", "runner-9", "https://rn-new:7840", check: CheckOf(groups)), Token("runner", "night"), default);
        Assert.True(refused.Refused);
        Assert.Contains("night", refused.Told);
        Assert.Contains("does not open the group's state", refused.Told);
        Assert.Contains("dbdatakit-console group-key take night", refused.Told);
        Assert.Equal(copy, await KeptAsync("runner-9"));
        // the copy that opens the check value is handed over
        Assert.Equal(copy, (await JoinAsync(Request("runner", "runner-9", "https://rn-new:7840", check: CheckOf(copy)), "night")).GroupKey);
    }

    [Fact]
    public async Task An_instance_that_holds_another_key_than_the_console_copy_is_refused_and_the_copy_stays()
    {
        var copy = (await JoinAsync(Request("gateway", "gateway-9", "https://gw-a:7822"), "sales")).GroupKey!;
        var other = GroupCipher.NewKey();
        var refused = await groups.PrepareAsync(Request("gateway", "gateway-9", "https://gw-b:7822", groupKey: other, check: CheckOf(other)), Token("gateway", "sales"), default);
        Assert.True(refused.Refused);
        Assert.Contains("gateway-9", refused.Told);
        Assert.Contains("sales", refused.Told);
        Assert.Contains("another key", refused.Told);
        Assert.Equal(copy, await KeptAsync("gateway-9"));
    }

    [Fact]
    public async Task A_group_with_a_key_nobody_at_the_join_holds_is_refused_and_no_key_is_made()
    {
        var refused = await groups.PrepareAsync(Request("runner", "runner-8", "https://rn-a:7840", check: CheckOf(GroupCipher.NewKey())), Token("runner", null), default);
        Assert.True(refused.Refused);
        Assert.Contains("group-key take", refused.Told);
        Assert.Null(await KeptAsync("runner-8"));
        // a key the instance sends that does not open its own group's state is not kept either
        var sent = await groups.PrepareAsync(Request("runner", "runner-8", "https://rn-a:7840", groupKey: GroupCipher.NewKey(), check: CheckOf(GroupCipher.NewKey())), Token("runner", null), default);
        Assert.True(sent.Refused);
        Assert.Null(await KeptAsync("runner-8"));
    }

    [Fact]
    public async Task Take_replaces_the_console_copy_with_the_key_an_instance_sends_and_says_when_nothing_changed()
    {
        var copy = (await JoinAsync(Request("runner", "runner-7", "https://rn-a:7840"), null)).GroupKey!;
        var groups = GroupCipher.NewKey();
        Assert.True(await ConsoleGroupKeyRing.ReplaceAsync(store, store, "runner-7", groups, default));
        Assert.Equal(groups, await KeptAsync("runner-7"));
        Assert.False(await ConsoleGroupKeyRing.ReplaceAsync(store, store, "runner-7", groups, default));
        await Assert.ThrowsAsync<FormatException>(() => ConsoleGroupKeyRing.ReplaceAsync(store, store, "runner-7", "not a key", default));
        Assert.NotEqual(copy, await KeptAsync("runner-7"));
    }

    [Fact]
    public async Task A_token_for_a_group_is_refused_for_another_state_database_and_for_an_instance_of_another_group()
    {
        await JoinAsync(Request("runner", "runner-1", "https://rn-a:7840"), "night");

        var other = await groups.PrepareAsync(Request("runner", "runner-9", "https://rn-z:7840"), Token("runner", "night"), default);
        Assert.True(other.Refused);
        Assert.Contains("not an instance of it", other.Told);
        Assert.Contains("runner-1", other.Reason);

        var moved = await groups.PrepareAsync(Request("runner", "runner-1", "https://rn-b:7840"), Token("runner", "day"), default);
        Assert.True(moved.Refused);
        Assert.Contains("an instance of group night", moved.Told);

        // a token that names no group: the instance is joined under the group the console knows it by
        var unnamed = await groups.PrepareAsync(Request("runner", "runner-1", "https://rn-b:7840"), Token("runner", null), default);
        Assert.Equal("night", unnamed.Handover!.Group);
        // the same group name is another group for another product
        Assert.False((await groups.PrepareAsync(Request("gateway", "gateway-5", "https://gw:7822"), Token("gateway", "night"), default)).Refused);
    }
}
