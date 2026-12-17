using System.Globalization;
using DbDataKit.Config.Yaml;

namespace DbDataKit.Web.Trust;

/// <summary>A server a console manages, as <c>instances.yaml</c> records it. <c>CertificateFingerprint</c> is the certificate the server presents now as far as the console knows; <see cref="Certificates"/> is every certificate the console accepts from it (<see cref="TrustedCertificates"/>). <c>KeyFingerprint</c> is the console key the server has on record, so a console in the middle of a key rotation knows which key to sign for it with. <c>Ceiling</c> is the most the server lets this console grant its users (a token that claims more is refused), as the pairing said; none when the entry predates it. <c>Generation</c> is the compatibility generation the server last reported (24a UC04); null when the entry predates it or the server states none.</summary>
public sealed record RegisteredInstance(string InstanceId, string Name, Uri Url, string CertificateFingerprint, int ApiVersion, DateTimeOffset? PairedAt, string? KeyFingerprint = null, ServerRole Ceiling = ServerRole.None, int? Generation = null)
{
    /// <summary>The trust list: every certificate a call to this server accepts. Empty means only <see cref="CertificateFingerprint"/>.</summary>
    public IReadOnlyList<TrustedCertificate> Certificates { get; init; } = [];

    /// <summary>When the console last renewed the server's certificate; null when it never has.</summary>
    public DateTimeOffset? Renewed { get; init; }

    /// <summary>The trust list as a call checks it: <see cref="Certificates"/>, or, for a server just paired, the one certificate it presented.</summary>
    public IReadOnlyList<TrustedCertificate> Trusted =>
        Certificates.Count > 0 ? Certificates : [new TrustedCertificate(CertificateFingerprint, PairedAt ?? DateTimeOffset.MinValue)];

    /// <summary>The fingerprints a call to this server accepts.</summary>
    public IReadOnlyList<string> Fingerprints => [.. Trusted.Select(c => c.Fingerprint)];

    /// <summary>Equal when every recorded value is, the trust list compared entry by entry (a list on its own compares by reference).</summary>
    public bool Equals(RegisteredInstance? other) =>
        other is not null && InstanceId == other.InstanceId && Name == other.Name && Url == other.Url && CertificateFingerprint == other.CertificateFingerprint
        && ApiVersion == other.ApiVersion && PairedAt == other.PairedAt && KeyFingerprint == other.KeyFingerprint && Ceiling == other.Ceiling
        && Generation == other.Generation && Renewed == other.Renewed && Certificates.SequenceEqual(other.Certificates);

    public override int GetHashCode() => HashCode.Combine(InstanceId, Url, CertificateFingerprint, ApiVersion, PairedAt, Generation);
}

/// <summary>
/// The servers a console is paired with: the <c>instances</c> list of the console's <c>instances.yaml</c>, one flow mapping each. It holds no secret: the trust
/// list of each server is certificate fingerprints (<c>certificates</c>, each with when it was added, its end and when it was last seen), the key that signs
/// for these servers is in the secret store (<see cref="ConsoleKeyStore"/>). An entry with no <c>certificates</c> list is refused naming the file.
/// Design: docs/install.md#renewing-the-management-certificates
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
            _ = int.TryParse(Text("apiVersion"), CultureInfo.InvariantCulture, out var version);
            DateTimeOffset? paired = Time(Text("paired"));
            if (entry.Get("certificates") is not YamlSequence && Text("fingerprint") is not null)
                throw new InvalidDataException($"{Path}: the entry of the server '{id}' has no 'certificates:' list; this console cannot read it. Remove the entry and join the server again from the Add a server screen.");
            var certificates = CertificatesOf(entry, paired);
            if (TrustedCertificates.Current(certificates) is not { } current) continue; // not trusted: it has no pin
            var ceiling = entry.Get("ceiling") is YamlSequence roles && ServerRoles.TryParse(roles.Items.OfType<YamlScalar>().Select(r => r.Value), out var parsed) ? parsed : ServerRole.None;
            // an entry written before the generation has no such key and reads as none, as an older console reads an entry that has it
            int? generation = int.TryParse(Text("generation"), CultureInfo.InvariantCulture, out var g) && g >= 1 ? g : null;
            if (all.All(i => i.InstanceId != id))
                all.Add(new RegisteredInstance(id, Text("name") ?? id, uri, current.Fingerprint, version, paired, Text("key"), ceiling, generation) { Certificates = certificates, Renewed = Time(Text("renewed")) });
        }
        return all;
    }

    private static DateTimeOffset? Time(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var when) ? when : null;

    /// <summary>The <c>certificates</c> list of an entry; empty when it has none.</summary>
    private static IReadOnlyList<TrustedCertificate> CertificatesOf(YamlMapping entry, DateTimeOffset? paired)
    {
        if (entry.Get("certificates") is YamlSequence list)
            return [.. list.Items.OfType<YamlMapping>()
                .Select(c => (Fingerprint: c.Get("fingerprint") is YamlScalar { Value.Length: > 0 } f ? f.Value : null, Map: c))
                .Where(c => c.Fingerprint is not null)
                .Select(c => new TrustedCertificate(c.Fingerprint!, Time((c.Map.Get("added") as YamlScalar)?.Value) ?? paired ?? DateTimeOffset.MinValue,
                    Time((c.Map.Get("expires") as YamlScalar)?.Value), Time((c.Map.Get("seen") as YamlScalar)?.Value)))];
        return [];
    }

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
    /// Raised after a server is recorded by a pairing or a join (<see cref="Add(PairedServer, string?, string?)"/>, <see cref="Add(JoinedServer, string?)"/>), on the thread that recorded it, so what
    /// the console keeps about each server (the operations it lists) is asked again at once. A handler only starts work; it never runs it on that thread.
    /// </summary>
    public event Action<RegisteredInstance>? Recorded;

    /// <summary>Records a pairing; pairing the same server again replaces its entry (a renewed certificate, a new address).</summary>
    public RegisteredInstance Add(PairedServer server, string? name = null, string? keyFingerprint = null) =>
        Announce(Write(new RegisteredInstance(server.InstanceId, string.IsNullOrWhiteSpace(name) ? server.Name : name, server.Url, server.CertificateFingerprint, server.ApiVersion, _clock.GetUtcNow(), keyFingerprint, server.Ceiling, server.Generation)
        {
            Certificates = [new TrustedCertificate(server.CertificateFingerprint, _clock.GetUtcNow(), Seen: _clock.GetUtcNow())],
        }));

    /// <summary>Records a server that joined this console (<see cref="JoinService"/>): its address and the certificate it presented there, pinned for every later call. A server that joins again replaces its entry.</summary>
    public RegisteredInstance Add(JoinedServer server, string? keyFingerprint = null) =>
        Announce(Write(new RegisteredInstance(server.InstanceId, server.Name, server.Address, server.CertificateFingerprint, ManagementApi.Version, server.JoinedAt, keyFingerprint, server.Ceiling, server.Generation)
        {
            Certificates = [new TrustedCertificate(server.CertificateFingerprint, server.JoinedAt, Seen: server.JoinedAt)],
        }));

    private RegisteredInstance Announce(RegisteredInstance instance)
    {
        Recorded?.Invoke(instance);
        return instance;
    }

    /// <summary>Records that the server now has the console key with this fingerprint.</summary>
    public RegisteredInstance SetKey(string instanceId, string keyFingerprint) =>
        Write((Find(instanceId) ?? throw new InvalidOperationException($"No instance '{instanceId}' is registered.")) with { KeyFingerprint = keyFingerprint });

    /// <summary>Records the compatibility generation the server reported (after an upgrade it reports another); the entry is rewritten only when it changed. Null when the instance is not registered.</summary>
    public RegisteredInstance? SetGeneration(string instanceId, int generation) =>
        Find(instanceId) is { } found ? found.Generation == generation ? found : Write(found with { Generation = generation }) : null;

    /// <summary>Adds <paramref name="fingerprint"/> to the server's trust list (or sets its end when it is there); the server's other certificates stay trusted.</summary>
    /// <remarks><paramref name="at"/> is the time to record (the renewal's clock); the registry's clock when null. The same holds for <see cref="Saw"/> and <see cref="Prune"/>.</remarks>
    public RegisteredInstance Trust(string instanceId, string fingerprint, DateTimeOffset? expires, DateTimeOffset? at = null) =>
        Change(instanceId, i => i with { Certificates = TrustedCertificates.Add(i.Trusted, fingerprint, expires, at ?? _clock.GetUtcNow()) });

    /// <summary>Records that the server presented <paramref name="fingerprint"/> now; with <paramref name="renewed"/>, that this was the end of a renewal.</summary>
    public RegisteredInstance Saw(string instanceId, string fingerprint, DateTimeOffset? expires, bool renewed = false, DateTimeOffset? at = null)
    {
        var now = at ?? _clock.GetUtcNow();
        return Change(instanceId, i =>
        {
            var seen = TrustedCertificates.Saw(i.Trusted, fingerprint, expires, now);
            return i with { CertificateFingerprint = TrustedCertificates.Current(seen)!.Fingerprint, Certificates = seen, Renewed = renewed ? now : i.Renewed };
        });
    }

    /// <summary>Removes the certificates of the server's trust list that have ended (never the last one). The entry is written only when something was removed.</summary>
    public RegisteredInstance Prune(string instanceId, DateTimeOffset? at = null)
    {
        var found = Find(instanceId) ?? throw new InvalidOperationException($"No instance '{instanceId}' is registered.");
        var pruned = TrustedCertificates.Prune(found.Trusted, at ?? _clock.GetUtcNow());
        return pruned.Count == found.Trusted.Count ? found : Write(found with { Certificates = pruned, CertificateFingerprint = TrustedCertificates.Current(pruned)!.Fingerprint });
    }

    private RegisteredInstance Change(string instanceId, Func<RegisteredInstance, RegisteredInstance> change) =>
        Write(change(Find(instanceId) ?? throw new InvalidOperationException($"No instance '{instanceId}' is registered.")));

    private static string Stamp(DateTimeOffset when) => YamlText.FlowScalar(when.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));

    private static string Certificate(TrustedCertificate c) =>
        $"{{fingerprint: {YamlText.FlowScalar(c.Fingerprint)}, added: {Stamp(c.Added)}{(c.Expires is { } end ? $", expires: {Stamp(end)}" : "")}{(c.Seen is { } seen ? $", seen: {Stamp(seen)}" : "")}}}";

    private RegisteredInstance Write(RegisteredInstance instance)
    {
        _file.Upsert(instance.InstanceId,
            $"{{id: {YamlText.FlowScalar(instance.InstanceId)}, name: {YamlText.FlowScalar(instance.Name)}, url: {YamlText.FlowScalar(instance.Url.AbsoluteUri)}, certificates: [{string.Join(", ", instance.Trusted.Select(Certificate))}], " +
            $"apiVersion: {instance.ApiVersion.ToString(CultureInfo.InvariantCulture)}, {(instance.KeyFingerprint is { } key ? $"key: {YamlText.FlowScalar(key)}, " : "")}{(instance.Ceiling != ServerRole.None ? $"ceiling: {YamlText.FlowList(ServerRoles.Names(instance.Ceiling))}, " : "")}{(instance.Generation is { } generation ? $"generation: {generation.ToString(CultureInfo.InvariantCulture)}, " : "")}{(instance.Renewed is { } renewed ? $"renewed: {Stamp(renewed)}, " : "")}paired: {Stamp(instance.PairedAt ?? _clock.GetUtcNow())}}}");
        return instance;
    }

    public bool Remove(string instanceId) => _file.Remove(instanceId);
}
