using System.Text.Json;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>
/// The keys of the groups this console manages, in its own encrypted store under <c>dbdatakit:server:group-key:&lt;instance id&gt;</c>. Every instance of a group
/// shares its state database and so its instance id, which makes the id the group's: a key kept for it opens the values of every instance of the group. One gate
/// for the whole console, so a join and a person joining an instance from the Servers page never make two keys for one group.
/// </summary>
public static class ConsoleGroupKeyRing
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static SecretName NameFor(string groupId) => new("server", "group-key", groupId);

    /// <summary>What the name of every group's key starts with: <c>dbdatakit:server:group-key:</c>.</summary>
    public static readonly string KeyPrefix = NameFor("g").ToString()[..^1];

    /// <summary>
    /// The group's key: the one the console keeps, else a new one, kept before it is returned. Only for a group that has no key yet, or whose key the console keeps:
    /// a join by token goes through <see cref="ForJoinAsync"/>, which checks the console's copy against what the joining instance holds.
    /// </summary>
    public static async Task<string> KeyOfAsync(ISecretStore store, ISecretProvider reader, string groupId, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            using (var held = await reader.TryResolveAsync(NameFor(groupId).ToRef(), ct))
                if (held is not null) return held.RevealString();
            var key = GroupCipher.NewKey();
            using var value = SecretValue.From(key);
            await store.SetAsync(NameFor(groupId), value, ct);
            return key;
        }
        finally { Gate.Release(); }
    }

    /// <summary>
    /// What a joining instance is handed, or why its join is refused. The console's copy is never replaced by a join:
    /// <list type="bullet">
    /// <item>The console keeps a copy: an instance that holds another key, or whose group's check value the copy does not open, is refused naming the group and the
    /// instance, and the copy stays as it is. Otherwise the instance is handed the copy.</item>
    /// <item>The console keeps none: the key the instance sends is kept (a group that made its own key before it joined a console), when it opens the group's check
    /// value. A group that has a key while neither the console nor the instance holds it is refused, and nothing is made: a new key would not open its state.</item>
    /// <item>Neither has a key and the group has none: a new key is made and kept.</item>
    /// </list>
    /// The refusal names <c>dbdatakit-console group-key take</c>, the explicit repair of a copy that is lost or wrong.
    /// Design: docs/configuration.md#the-group-keys
    /// </summary>
    /// <param name="offered">The key the joining instance holds, which it checked against the group's check value at its start; null when it holds none.</param>
    /// <param name="check">The group's check value in the state the instance shares; null when the group has no key yet.</param>
    public static async Task<GroupKeyDecision> ForJoinAsync(ISecretStore store, ISecretProvider reader, string groupId, string groupName, string instanceName, string? offered, string? check, CancellationToken ct)
    {
        var take = $"If the console's copy is the wrong one, take the group's key from an instance that holds it, on the console's machine: dbdatakit-console group-key take {groupName} --from <instance address> --code <code>, or the Take the group's key button on the Servers page.";
        await Gate.WaitAsync(ct);
        try
        {
            string? held;
            using (var kept = await reader.TryResolveAsync(NameFor(groupId).ToRef(), ct)) held = kept?.RevealString();
            if (offered is not null && check is not null && !GroupCipher.Opens(offered, check))
                return GroupKeyDecision.Refuse($"{instanceName} sent a key for group {groupName} that does not open the group's state",
                    $"The key this instance holds for group {groupName} does not open the group's state. Nothing was kept.");
            if (held is not null)
            {
                if (offered is not null && !GroupCipher.Same(offered, held))
                    return GroupKeyDecision.Refuse($"{instanceName} holds another key for group {groupName} than this console's copy; the console's copy is unchanged",
                        $"Instance {instanceName} holds another key for group {groupName} than the console's copy. Nothing was changed, on the console or here. {take}");
                if (check is not null && !GroupCipher.Opens(held, check))
                    return GroupKeyDecision.Refuse($"this console's copy of group {groupName}'s key does not open the group's state; the copy is unchanged",
                        $"The console's copy of group {groupName}'s key does not open the group's state, so instance {instanceName} would not be able to read it. Nothing was changed. {take}");
                return new GroupKeyDecision(held);
            }
            if (offered is null && check is not null)
                return GroupKeyDecision.Refuse($"group {groupName} has a key that neither this console nor {instanceName} holds",
                    $"Group {groupName} has a key that neither the console nor instance {instanceName} holds, so the console has no key to hand over. " +
                    $"Take the key from an instance that holds it: dbdatakit-console group-key take {groupName} --from <instance address>. If it is lost everywhere, run group-key reset --yes on a machine of the group.");
            var key = offered ?? GroupCipher.NewKey();
            using var value = SecretValue.From(key);
            await store.SetAsync(NameFor(groupId), value, ct);
            return new GroupKeyDecision(key);
        }
        finally { Gate.Release(); }
    }

    /// <summary>
    /// Replaces the console's copy of the group's key with <paramref name="key"/>, the key an instance of the group sent from its own store (<c>group-key take</c>);
    /// returns whether the copy changed. The instance sends only a key that opens the group's check value.
    /// </summary>
    public static async Task<bool> ReplaceAsync(ISecretStore store, ISecretProvider reader, string groupId, string key, CancellationToken ct)
    {
        _ = GroupCipher.Parse(key, "The key the instance sent");
        await Gate.WaitAsync(ct);
        try
        {
            using (var kept = await reader.TryResolveAsync(NameFor(groupId).ToRef(), ct))
                if (kept is not null && GroupCipher.Same(kept.RevealString(), key)) return false;
            using var value = SecretValue.From(key);
            await store.SetAsync(NameFor(groupId), value, ct);
            return true;
        }
        finally { Gate.Release(); }
    }

    /// <summary>Whether the console keeps a key for the group.</summary>
    public static async Task<bool> HeldAsync(ISecretProvider reader, string groupId, CancellationToken ct)
    {
        using var held = await reader.TryResolveAsync(NameFor(groupId).ToRef(), ct);
        return held is not null;
    }
}

/// <summary>What a joining instance is handed of its group's key, or why the join is refused (<see cref="Reason"/> for the console's audit, <see cref="Told"/> for the instance).</summary>
public sealed record GroupKeyDecision(string? Key, string? Reason = null, string? Told = null)
{
    public bool Refused => Reason is not null;

    public static GroupKeyDecision Refuse(string reason, string told) => new(null, reason, told);
}

/// <summary>
/// What a joining server is handed about its group, and whether it may join the group its token names (<see cref="IJoinGroups"/>). The console keeps, in its
/// state's settings, each group's first instance: the product, the group's name, the address it joined from and the listen settings it reported, and for a named
/// group the instance id it belongs to. A further instance of the group (the same instance id, joining from another address) is handed the group's key and, for a
/// Gateway, the first instance's listen settings, so it listens on the same ports. A token for a group whose instances share another state database is refused,
/// as is a token for another group than the one the instance is known under.
/// Design: docs/install.md#joining-the-console
/// </summary>
public sealed class ConsoleJoinGroups(StateDatabase state, EncryptedFileSecretStore keys) : IJoinGroups
{
    private const string InstancePrefix = "join-group:";
    private const string NamePrefix = "join-group-name:";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The products whose groups keep a key the console makes: the Gateway and the Runner.</summary>
    public static bool TakesKey(string product) => product is "gateway" or "runner";

    /// <summary>The products whose further instances take their group's listen settings: the Gateway.</summary>
    public static bool TakesListeners(string product) => product == "gateway";

    /// <summary>A group's first instance as the console keeps it.</summary>
    public sealed record GroupRecord(string Product, string? Group, string Address, Dictionary<string, string[]>? Listeners);

    private readonly GroupSettings _settings = new(state);

    public GroupRecord? Find(string instanceId)
    {
        if (_settings.Get(InstancePrefix + instanceId) is not { } text) return null;
        try { return JsonSerializer.Deserialize<GroupRecord>(text, Json); }
        catch (JsonException) { return null; }
    }

    /// <summary>The instance id a named group of <paramref name="product"/> belongs to; null when no instance joined with that group yet.</summary>
    public string? InstanceOf(string product, string group) => _settings.Get(NamePrefix + product + ":" + group);

    public async Task<JoinGroupDecision> PrepareAsync(DbDataKit.Web.Trust.JoinRequest request, JoinTokenRecord token, CancellationToken ct)
    {
        var product = request.Product!;
        var instance = request.InstanceId!;
        var group = request.Group ?? token.Group;
        var known = Find(instance);
        if (group is not null)
        {
            if (InstanceOf(product, group) is { } owner && owner != instance)
                return JoinGroupDecision.Refuse(
                    $"token {token.Id} is for group {group}, whose instances are {owner}; the server is {instance}, which shares another state database",
                    $"The join token was made for group {group}, and this server is not an instance of it: the instances of a group share one state database, and this one has its own. " +
                    $"Point this server's state at the group's database, or make a command for a group of its own on the console.");
            if (known?.Group is { } was && was != group)
                return JoinGroupDecision.Refuse(
                    $"token {token.Id} is for group {group}, the server is an instance of group {was}",
                    $"The join token was made for group {group}, and this server is an instance of group {was}. Make a command for group {was} on the console.");
        }

        string? key = null;
        if (TakesKey(product))
        {
            var decision = await ConsoleGroupKeyRing.ForJoinAsync(keys, keys, instance, group ?? known?.Group ?? instance, request.Name ?? instance, request.GroupKey, request.GroupCheck, ct);
            if (decision.Refused) return JoinGroupDecision.Refuse(decision.Reason!, decision.Told!);
            key = decision.Key;
        }
        // the first instance's ports, for another instance of its group; the instance that joined first, joining again from its address, keeps its own
        var listeners = TakesListeners(product) && known is { Listeners: { } first } && !SameAddress(known.Address, request.Address) ? first : null;
        return new JoinGroupDecision(new JoinGroupHandover(key, listeners, Link: null, Group: request.Group is null && token.Group is null ? known?.Group : null));
    }

    /// <summary>
    /// Where a further instance of a group listens once it has joined: an instance handed the first instance's listen settings (a Gateway) moves to the
    /// group's management port, <paramref name="group"/>'s, on its own host; any other listens where it joined from.
    /// </summary>
    public Uri InstanceAddress(JoinedServer server, Uri group) =>
        TakesListeners(server.Product) && Find(server.InstanceId) is { Listeners: not null } ? new UriBuilder(server.Address) { Port = group.Port }.Uri : server.Address;

    /// <summary>
    /// Records a server that joined: the group's first instance (or the first instance joining again from its address, with the listen settings it reports now) and,
    /// for a named group, which instance id it is. A further instance of the group changes nothing.
    /// </summary>
    public void Record(JoinedServer server)
    {
        var name = InstancePrefix + server.InstanceId;
        var address = server.Address.GetLeftPart(UriPartial.Authority);
        var stored = _settings.Get(name);
        var known = Find(server.InstanceId);
        var record = new GroupRecord(server.Product, server.Group ?? known?.Group, address, server.Listeners is { } l ? new Dictionary<string, string[]>(l) : null);
        if (stored is null) _settings.Put(name, JsonSerializer.Serialize(record, Json));
        else if (known is not null && SameAddress(known.Address, address)) _settings.Put(name, JsonSerializer.Serialize(record, Json), stored);
        if (record.Group is { } group) _settings.Put(NamePrefix + server.Product + ":" + group, server.InstanceId);
    }

    private static bool SameAddress(string? a, string? b) =>
        a is not null && b is not null && string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
}
