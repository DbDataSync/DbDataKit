namespace DbDataKit.Web.Trust;

/// <summary>
/// One certificate on a trust list: its fingerprint (<see cref="PairingProof.CertificateFingerprint"/>), when it was added, when it ends, and when the other
/// side was last seen presenting it. <see cref="Expires"/> and <see cref="Seen"/> are null for an entry made before they were known.
/// </summary>
public sealed record TrustedCertificate(string Fingerprint, DateTimeOffset Added, DateTimeOffset? Expires = null, DateTimeOffset? Seen = null)
{
    public bool ExpiredAt(DateTimeOffset now) => Expires is { } end && end <= now;
}

/// <summary>
/// The certificates a console accepts from one server, or a server from one console: any certificate on the list is accepted, so the old certificate and
/// its renewed one are both good while a renewal goes on. An entry that has ended is removed, except the last one, which stays so the link can still
/// be used to renew it (a server that was off until after its certificate ended is renewed over the old link instead of being paired again).
/// Design: docs/install.md#renewing-the-management-certificates
/// </summary>
public static class TrustedCertificates
{
    /// <summary>The list with <paramref name="fingerprint"/> on it: added at <paramref name="now"/>, or, when it is there already, with its end set.</summary>
    public static IReadOnlyList<TrustedCertificate> Add(IReadOnlyList<TrustedCertificate> list, string fingerprint, DateTimeOffset? expires, DateTimeOffset now) =>
        list.Any(c => c.Fingerprint == fingerprint)
            ? [.. list.Select(c => c.Fingerprint == fingerprint ? c with { Expires = expires ?? c.Expires } : c)]
            : [.. list, new TrustedCertificate(fingerprint, now, expires)];

    /// <summary>The list with the entry of <paramref name="fingerprint"/> marked as seen at <paramref name="now"/> (and its end set when known); unchanged when it is not listed.</summary>
    public static IReadOnlyList<TrustedCertificate> Saw(IReadOnlyList<TrustedCertificate> list, string fingerprint, DateTimeOffset? expires, DateTimeOffset now) =>
        [.. list.Select(c => c.Fingerprint == fingerprint ? c with { Seen = now, Expires = expires ?? c.Expires } : c)];

    /// <summary>The list without the entries that ended by <paramref name="now"/>, keeping the newest when every entry has ended.</summary>
    public static IReadOnlyList<TrustedCertificate> Prune(IReadOnlyList<TrustedCertificate> list, DateTimeOffset now)
    {
        var live = list.Where(c => !c.ExpiredAt(now)).ToList();
        return live.Count > 0 ? live : list.Count > 0 ? [Current(list)!] : [];
    }

    /// <summary>
    /// The certificate the other side presents now, as far as is known: the one seen most recently, else the one added last. Of two seen at the same
    /// moment (the old one at the start of a renewal, the new one at its end), the one added later.
    /// </summary>
    public static TrustedCertificate? Current(IReadOnlyList<TrustedCertificate> list)
    {
        var ordered = list.Select((c, i) => (Certificate: c, Index: i)).OrderByDescending(c => c.Certificate.Added).ThenByDescending(c => c.Index).Select(c => c.Certificate).ToList();
        return ordered.Where(c => c.Seen is not null).OrderByDescending(c => c.Seen).FirstOrDefault() ?? ordered.FirstOrDefault();
    }

    public static bool Accepts(IEnumerable<TrustedCertificate> list, string fingerprint) => list.Any(c => string.Equals(c.Fingerprint, fingerprint, StringComparison.Ordinal));
}
