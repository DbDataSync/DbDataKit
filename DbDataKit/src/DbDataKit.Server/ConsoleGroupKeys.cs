using System.Text.Json;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using DbDataKit.State;
using DbDataKit.Web.Auth;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>What joining an instance to its group did: the status and words to answer with, and whether the instance already held the key.</summary>
public sealed record GroupJoin(int Status, string? Error, string Instance, bool Already = false)
{
    public bool Ok => Status is >= 200 and < 300;
}

/// <summary>What taking a group's key from one of its instances did: the status and words to answer with, and whether the console's copy changed.</summary>
public sealed record GroupKeyTake(int Status, string? Error, string Instance, bool Changed = false)
{
    public bool Ok => Status is >= 200 and < 300;
}

/// <summary>
/// The keys of the groups this console manages: a group whose instances share a state database keeps what is sent to it (a run login) in that state, encrypted with a key every
/// instance holds. The console makes the key the first time it joins an instance of the group and keeps it in its own encrypted store (<c>dbdatakit:server:group-key:&lt;group id&gt;</c>); joining hands it to the instance over the
/// paired channel (<c>PUT /api/v1/group/key</c>, as the signed-in administrator), so nobody copies a key by hand. Pairing a runner joins the instance paired with; another instance of the same group is joined by its address and a
/// pairing code made on it, which proves it serves the group (the pairing answer carries the group's id) and pins its certificate before the key is sent. A copy that is lost or does not open the group's state is
/// never replaced by a join; <see cref="TakeAsync"/> takes it from an instance that holds it, as an explicit, audited step. The key is in no log, argument, audit entry or answer of the console; the audit
/// (<see cref="JoinVerb"/>) names who joined which instance of which group. Only a Runner group is joined this way: a server that joins by a token gets its group's key in the join's answer (<see cref="ConsoleJoinGroups"/>, the same key).
/// </summary>
public sealed class ConsoleGroupKeys(EncryptedFileSecretStore store, ConsoleInstances instances, ConsoleRelay relay, ConsoleKeyStore keys, AuditLog audit, CurrentUser current)
{
    public const string JoinVerb = "server.group.join";

    /// <summary>The audit verb of <see cref="TakeAsync"/>: the console's copy of a group's key taken from one of its instances.</summary>
    public const string TakeVerb = "server.group.key.take";

    /// <summary>The instance call that sends its group's key (<see cref="GroupKeyApi"/>).</summary>
    public const string SendPath = "/api/v1/group/key/send";

    /// <summary>The products whose groups take their key from the console.</summary>
    public static bool TakesKey(string? product) => product == ServerProducts.Runner;

    public static SecretName NameFor(string groupId) => ConsoleGroupKeyRing.NameFor(groupId);

    /// <summary>The group's key, made the first time (the same key a join by token hands an instance of the group).</summary>
    private Task<string> KeyOfAsync(string groupId, CancellationToken ct) => ConsoleGroupKeyRing.KeyOfAsync(store, store, groupId, ct);

    /// <summary>The repair the words of a refused join name: take the key from an instance of the group that holds it.</summary>
    public static string TakeFix(string group) =>
        $"Take the group's key from an instance that holds it: the Take the group's key button on the Servers page, or dbdatakit-console group-key take {group} [--from <instance address> --code <code>] on the console's machine.";

    /// <summary>
    /// Joins an instance of <paramref name="group"/> (a registered server): the one at its registered address when <paramref name="url"/> is null, else the instance at <paramref name="url"/>, paired first with
    /// <paramref name="code"/> (made on that instance, or on any instance of the group, since the group shares its codes) without changing the registered address.
    /// </summary>
    public async Task<GroupJoin> JoinAsync(RegisteredInstance group, Uri? url, string? code, CancellationToken ct)
    {
        var where = (url ?? group.Url).AbsoluteUri.TrimEnd('/');
        var (target, problem) = await ReachAsync(group, url, code, ct);
        if (target is null) return Record(group, where, new GroupJoin(problem!.Value.Status, problem.Value.Error, where));

        // a group that has a key the console does not keep would refuse a new one, and none is made: the console's copy is repaired by taking it from an instance
        if (!await ConsoleGroupKeyRing.HeldAsync(store, group.InstanceId, ct))
        {
            var (held, answer) = await relay.CallAsync(target, HttpMethod.Get, "/api/v1/group/key", null, ct);
            if (held == 200 && answer?["group_has_key"]?.GetValue<bool>() == true)
                return Record(group, where, new GroupJoin(409, $"{group.Name} has a key this console does not keep, so the console has none to hand over. {TakeFix(group.Name)}", where));
        }
        var key = await KeyOfAsync(group.InstanceId, ct);
        var (status, body) = await relay.CallAsync(target, HttpMethod.Put, "/api/v1/group/key", new { key }, ct);
        var outcome = status switch
        {
            200 => new GroupJoin(200, null, where, body?["already"]?.GetValue<bool>() ?? false),
            // the instance checked the console's copy against the group's check value and kept nothing
            409 => new GroupJoin(409, $"The console's copy of {group.Name}'s key does not open the group's state, so {where} kept nothing. {TakeFix(group.Name)}", where),
            _ => new GroupJoin(status, body?["error"]?.GetValue<string>() ?? $"{group.Name} did not take the group's key ({status}).", where),
        };
        return Record(group, where, outcome);
    }

    /// <summary>
    /// Replaces the console's copy of <paramref name="group"/>'s key with the key an instance of the group holds: the one at its registered address when <paramref name="url"/> is null, else the
    /// instance at <paramref name="url"/>, paired first with <paramref name="code"/>. The instance sends only a key that opens the group's check value, so a copy that is lost or wrong is repaired,
    /// and no other key can replace it. The call is made as the signed-in person, or, from the console's command line (<paramref name="byCommand"/>, the account that ran it), with
    /// <paramref name="send"/>, which the command line makes as the console. Audited as <see cref="TakeVerb"/>, never the key.
    /// Design: docs/configuration.md#the-group-keys
    /// </summary>
    public async Task<GroupKeyTake> TakeAsync(RegisteredInstance group, Uri? url, string? code, CancellationToken ct, string? byCommand = null,
        Func<RegisteredInstance, CancellationToken, Task<(int Status, System.Text.Json.Nodes.JsonNode? Body)>>? send = null)
    {
        var where = (url ?? group.Url).AbsoluteUri.TrimEnd('/');
        GroupKeyTake Done(GroupKeyTake take)
        {
            audit.Record(new AuditEvent("person", byCommand ?? current.Id ?? "unknown", TakeVerb, take.Ok ? AuditEvent.Ok : AuditEvent.Refused, ViaKind: byCommand is null ? "console" : "command", ViaId: "console",
                TargetKind: "server", TargetId: group.InstanceId, Detail: JsonSerializer.Serialize(new { group = group.Name, instance = where, status = take.Status, changed = take.Changed, error = take.Error })));
            return take;
        }

        var product = (await instances.StatusAsync(group, ct)).Product;
        if (product is not null && product is not (ServerProducts.Runner or ServerProducts.Gateway))
            return Done(new GroupKeyTake(400, $"{group.Name} is a {product}, whose group keeps no key.", where));
        var (target, problem) = await ReachAsync(group, url, code, ct);
        if (target is null) return Done(new GroupKeyTake(problem!.Value.Status, problem.Value.Error, where));
        var (status, body) = send is null ? await relay.CallAsync(target, HttpMethod.Post, SendPath, new { }, ct) : await send(target, ct);
        if (status != 200 || body?["key"]?.GetValue<string>() is not { } key)
            return Done(new GroupKeyTake(status == 200 ? 502 : status, body?["error"]?.GetValue<string>() ?? $"{where} did not send the group's key ({status}).", where));
        bool changed;
        try { changed = await ConsoleGroupKeyRing.ReplaceAsync(store, store, group.InstanceId, key, ct); }
        catch (FormatException ex) { return Done(new GroupKeyTake(502, $"{where} sent something that is not a key: {ex.Message}", where)); }
        return Done(new GroupKeyTake(200, null, where, changed));
    }

    /// <summary>The instance to call: the registered one, or the one at <paramref name="url"/> once paired with <paramref name="code"/> and shown to be an instance of the group.</summary>
    private async Task<(RegisteredInstance? Target, (int Status, string Error)? Problem)> ReachAsync(RegisteredInstance group, Uri? url, string? code, CancellationToken ct)
    {
        var where = (url ?? group.Url).AbsoluteUri.TrimEnd('/');
        if (url is null || url == group.Url) return (group, null);
        if (url.Scheme != Uri.UriSchemeHttps) return (null, (400, "The address is an https address, such as https://runner-2.example:7840."));
        if (string.IsNullOrWhiteSpace(code)) return (null, (400, "A pairing code made on that instance is needed (dbdatakit-runner or dbdatakit-gateway server pair there): it proves the instance serves the group before a key is sent."));
        PairedServer paired;
        try { paired = await PairingClient.PairAsync(url, code.Trim(), await keys.GetOrCreateAsync(ct), ClientKind.Console, ConsoleInstances.ClientName, ct); }
        catch (Exception ex) when (ex is PairingFailedException or IncompatibleServerException) { return (null, (400, ex.Message)); }
        if (paired.InstanceId != group.InstanceId)
            return (null, (409, $"The server at {where} is not an instance of {group.Name}: it answers as {paired.Name} ({paired.InstanceId}), so it shares another state database. Nothing was sent."));
        return (group with { Url = url, CertificateFingerprint = paired.CertificateFingerprint, Certificates = [] }, null);
    }

    /// <summary>Joins the instance just paired with when its group takes its key from the console; what went wrong is the answer's words (the pairing itself stands).</summary>
    public async Task<GroupJoin?> JoinPairedAsync(RegisteredInstance paired, CancellationToken ct) =>
        TakesKey((await instances.StatusAsync(paired, ct)).Product) ? await JoinAsync(paired, null, null, ct) : null;

    private GroupJoin Record(RegisteredInstance group, string instance, GroupJoin join)
    {
        audit.Record(new AuditEvent("person", current.Id ?? "unknown", JoinVerb, join.Ok ? AuditEvent.Ok : AuditEvent.Refused, ViaKind: "console", ViaId: "console", TargetKind: "server", TargetId: group.InstanceId,
            Detail: JsonSerializer.Serialize(new { group = group.Name, instance, status = join.Status, already = join.Already, error = join.Error })));
        return join;
    }
}
