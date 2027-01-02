using System.Globalization;
using DbDataKit.Config.Yaml;

namespace DbDataKit.Web.Trust;

/// <summary>
/// A server a console manages, as <c>instances.yaml</c> records it: its address, the trusted suite peer it is (<see cref="Kind"/> and <see cref="Group"/>,
/// which a call to it expects of its suite certificate), the most it lets the console grant its users (<see cref="Ceiling"/>, from its join token), and the
/// compatibility generation it last reported (<see cref="Generation"/>; null when it states none).
/// </summary>
public sealed record RegisteredInstance(string InstanceId, string Name, Uri Url, string Kind, string? Group, int ApiVersion, DateTimeOffset? JoinedAt, ServerRole Ceiling = ServerRole.None, int? Generation = null) : IGroupInstances
{
    string IGroupInstances.GroupKey => InstanceId;

    /// <summary>Where the services read through it, for an ODBC proxy: its Flight listener, as its join told the console (<c>flight:</c>); null for every other server.</summary>
    public Uri? Flight { get; init; }

    /// <summary>
    /// The address of each instance of the server's group that joined, the first instance's (<see cref="Url"/>) first. The instances of a group share
    /// one instance id and one suite name, so an address is all that tells them apart; a call to the group may go to any of them.
    /// Design: docs/install.md#joining-the-console
    /// </summary>
    public IReadOnlyList<Uri> Addresses
    {
        get => _addresses is { Count: > 0 } held ? held : [Url];
        init => _addresses = [.. value.DistinctBy(Authority, StringComparer.OrdinalIgnoreCase)];
    }

    private readonly IReadOnlyList<Uri>? _addresses;

    /// <summary>The scheme, host and port of an address, which is what tells two instances apart.</summary>
    public static string Authority(Uri address) => address.GetLeftPart(UriPartial.Authority);

    /// <summary>Two entries are equal when they record the same server: its fields, its Flight listener and its instances' addresses in order.</summary>
    public bool Equals(RegisteredInstance? other) =>
        other is not null && InstanceId == other.InstanceId && Name == other.Name && Url == other.Url && Kind == other.Kind && Group == other.Group && ApiVersion == other.ApiVersion
        && JoinedAt == other.JoinedAt && Ceiling == other.Ceiling && Generation == other.Generation && Flight == other.Flight && Addresses.SequenceEqual(other.Addresses);

    public override int GetHashCode() => HashCode.Combine(InstanceId, Url, Kind, Group);

    /// <summary>Whether <paramref name="address"/> is one of the group's instances.</summary>
    public bool Holds(Uri address) => GroupAddresses.Holds(this, address);

    /// <summary>The ODBC proxy this entry is, as the published policy lists it; null when it is not a proxy, or its join told no Flight listener.</summary>
    public DbDataKit.Trust.JoinedProxy? AsProxy() =>
        Kind == DbDataKit.Trust.SuiteKinds.Proxy && Flight is { } flight && Group is { Length: > 0 } group ? new(Name, InstanceId, group, flight) : null;

    /// <summary>The suite's trust domain, which the server's name is in (<c>peer:</c>); null for an entry made in memory and never recorded.</summary>
    public string? TrustDomain { get; init; }

    /// <summary>The peer the server's suite certificate names. Throws <see cref="InvalidOperationException"/> for an entry with no <see cref="TrustDomain"/>.</summary>
    public DbDataKit.Trust.SuiteName Peer => TrustDomain is { } domain
        ? DbDataKit.Trust.SuiteName.Of(domain, Kind, DbDataKit.Trust.SuiteKinds.NameGroup(Kind, Group), InstanceId)
        : throw new InvalidOperationException($"The entry of the server '{InstanceId}' names no trust domain, so it names no suite certificate.");

    /// <summary>The server as a person reads it: its name when the entry has a trust domain, else its kind, group and instance.</summary>
    public string Describe() => TrustDomain is not null ? Peer.ToString() : $"{Kind} {(Group is { } g ? g + " " : "")}{InstanceId}";

    /// <summary>What a call to the server takes of its certificate: its kind and its group.</summary>
    public DbDataKit.Trust.SuiteExpectation Expect => DbDataKit.Trust.SuiteExpectation.Exactly(Kind, Group);
}

/// <summary>
/// The servers a console manages: the <c>instances</c> list of the console's <c>instances.yaml</c>, one flow mapping each, written when a server joins. It
/// holds no secret and pins no certificate: a call to a server takes its suite certificate when it names the peer the entry records (<c>peer</c>). An entry
/// with no <c>peer</c> (one written by an earlier version) is refused, naming the file and the server.
/// Design: docs/suite-trust.md#every-call-between-trusted-suite-peers
/// </summary>
public sealed class InstanceRegistry(string path, TimeProvider? clock = null)
{
    public const string Key = "instances";

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly YamlListFile _file = new(path, Key);

    public string Path => _file.Path;

    public IReadOnlyList<RegisteredInstance> All()
    {
        var all = new List<RegisteredInstance>();
        foreach (var entry in _file.Entries())
        {
            string? Text(string name) => entry.Get(name) is YamlScalar { Value.Length: > 0 } s ? s.Value : null;
            if (Text("id") is not { } id || Text("url") is not { } url || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) continue;
            if (Text("peer") is not { } text)
                throw new InvalidDataException($"{Path}: the entry of the server '{id}' names no suite certificate ('peer:'), as an entry written by an earlier version did; this console cannot call it. Remove the entry and join the server again from the Add a server screen.");
            if (DbDataKit.Trust.SuiteName.Read(text, out var problem) is not { } peer || peer.Instance != id)
                throw new InvalidDataException($"{Path}: the entry of the server '{id}' does not name its suite certificate ('peer: {text}'{(problem is null ? $", not the instance {id}" : ": " + problem)}); this console cannot call it. Remove the entry and join the server again from the Add a server screen.");
            _ = int.TryParse(Text("apiVersion"), CultureInfo.InvariantCulture, out var version);
            var ceiling = entry.Get("ceiling") is YamlSequence roles && ServerRoles.TryParse(roles.Items.OfType<YamlScalar>().Select(r => r.Value), out var parsed) ? parsed : ServerRole.None;
            int? generation = int.TryParse(Text("generation"), CultureInfo.InvariantCulture, out var g) && g >= 1 ? g : null;
            Uri? flight = Text("flight") is { } f && Uri.TryCreate(f, UriKind.Absolute, out var parsedFlight) && parsedFlight.Scheme == Uri.UriSchemeHttps ? parsedFlight : null;
            // the first instance's address, then each further instance's, as their joins recorded them
            List<Uri> addresses = [uri];
            if (entry.Get("addresses") is YamlSequence listed)
                foreach (var item in listed.Items.OfType<YamlScalar>())
                    if (Uri.TryCreate(item.Value, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps) addresses.Add(address);
            if (all.All(i => i.InstanceId != id))
                all.Add(new RegisteredInstance(id, Text("name") ?? id, uri, peer.Kind, peer.Group, version, Time(Text("joined")), ceiling, generation) { Flight = flight, Addresses = addresses, TrustDomain = peer.Domain });
        }
        return all;
    }

    private static DateTimeOffset? Time(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var when) ? when : null;

    /// <summary>The instance with this id or, failing that, this name (ignoring case); null when none or when the name is ambiguous.</summary>
    public RegisteredInstance? Find(string idOrName)
    {
        var all = All();
        if (all.FirstOrDefault(i => i.InstanceId == idOrName) is { } byId) return byId;
        var byName = all.Where(i => string.Equals(i.Name, idOrName, StringComparison.OrdinalIgnoreCase)).ToList();
        return byName.Count == 1 ? byName[0] : null;
    }

    public IReadOnlyList<string> Problems => _file.Problems;

    /// <summary>
    /// Raised after a server is recorded by a join (<see cref="Add(JoinedServer)"/>), on the thread that recorded it, so what the console keeps about
    /// each server (the operations it lists) is asked again at once. A handler only starts work; it never runs it on that thread.
    /// </summary>
    public event Action<RegisteredInstance>? Recorded;

    /// <summary>Records a server that joined this console (<see cref="JoinService"/>): its address and the peer its suite certificate names. A server that joins again replaces its entry.</summary>
    public RegisteredInstance Add(JoinedServer server)
    {
        var kind = DbDataKit.Trust.SuiteKinds.ForProduct(server.Product) ?? throw new ArgumentException($"'{server.Product}' is not a server that joins.", nameof(server));
        // an ODBC proxy tells its Flight listener at its join; the services that read through it find it by its name in the published policy
        var flight = kind == DbDataKit.Trust.SuiteKinds.Proxy && server.Listeners?.GetValueOrDefault(DbDataKit.Trust.JoinedProxy.FlightListenSetting) is [var listen, ..]
            ? DbDataKit.Trust.JoinedProxy.FlightAddress(server.Address, listen) : null;
        // the first instance joining again from its address keeps the addresses of the group's other instances
        var others = Find(server.InstanceId)?.Addresses.Skip(1) ?? [];
        var domain = server.TrustDomain ?? throw new ArgumentException($"The server '{server.InstanceId}' joined with no trust domain, so its entry would name no suite certificate.", nameof(server));
        var instance = Write(new RegisteredInstance(server.InstanceId, server.Name, server.Address, kind, server.Group, ManagementApi.Version, server.JoinedAt, server.Ceiling, server.Generation)
            { Flight = flight, Addresses = [server.Address, .. others], TrustDomain = domain });
        Recorded?.Invoke(instance);
        return instance;
    }

    /// <summary>
    /// Records the address of a further instance of a registered group, which joined from <paramref name="address"/>: the group's entry keeps the first
    /// instance's address and lists this one after it. Null when the group is not registered; the entry as it is when it lists the address already.
    /// </summary>
    public RegisteredInstance? AddAddress(string instanceId, Uri address) =>
        Find(instanceId) is not { } found ? null : found.Holds(address) ? found : Write(found with { Addresses = [.. found.Addresses, new Uri(RegisteredInstance.Authority(address))] });

    /// <summary>
    /// Removes the address of one instance of a group, which no longer runs there; the group keeps its other instances. The first instance's address
    /// (<see cref="RegisteredInstance.Url"/>) is the group's own and is not removed: forgetting it is forgetting the server. False when the group does not
    /// list the address.
    /// </summary>
    public bool RemoveAddress(string instanceId, Uri address)
    {
        if (Find(instanceId) is not { } found || !found.Holds(address) || string.Equals(RegisteredInstance.Authority(found.Url), RegisteredInstance.Authority(address), StringComparison.OrdinalIgnoreCase))
            return false;
        Write(found with { Addresses = [.. found.Addresses.Where(a => !string.Equals(RegisteredInstance.Authority(a), RegisteredInstance.Authority(address), StringComparison.OrdinalIgnoreCase))] });
        return true;
    }

    /// <summary>Records the compatibility generation the server reported (after an upgrade it reports another); the entry is rewritten only when it changed. Null when the instance is not registered.</summary>
    public RegisteredInstance? SetGeneration(string instanceId, int generation) =>
        Find(instanceId) is { } found ? found.Generation == generation ? found : Write(found with { Generation = generation }) : null;

    private static string Stamp(DateTimeOffset when) => YamlText.FlowScalar(when.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));

    private RegisteredInstance Write(RegisteredInstance instance)
    {
        _file.Upsert(instance.InstanceId,
            $"{{id: {YamlText.FlowScalar(instance.InstanceId)}, name: {YamlText.FlowScalar(instance.Name)}, url: {YamlText.FlowScalar(instance.Url.AbsoluteUri)}, peer: {YamlText.FlowScalar(instance.Peer.ToString())}, " +
            $"apiVersion: {instance.ApiVersion.ToString(CultureInfo.InvariantCulture)}, {(instance.Ceiling != ServerRole.None ? $"ceiling: {YamlText.FlowList(ServerRoles.Names(instance.Ceiling))}, " : "")}{(instance.Generation is { } generation ? $"generation: {generation.ToString(CultureInfo.InvariantCulture)}, " : "")}{(instance.Flight is { } f ? $"flight: {YamlText.FlowScalar(f.GetLeftPart(UriPartial.Authority))}, " : "")}{(instance.Addresses.Count > 1 ? $"addresses: {YamlText.FlowList(instance.Addresses.Skip(1).Select(RegisteredInstance.Authority))}, " : "")}joined: {Stamp(instance.JoinedAt ?? _clock.GetUtcNow())}}}");
        return instance;
    }

    public bool Remove(string instanceId) => _file.Remove(instanceId);
}
