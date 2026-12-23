using System.Security.Cryptography.X509Certificates;
using DbDataKit.Hosting.Certificates;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.State;

namespace DbDataGateway.Server.Tls;

/// <summary>
/// The self-signed certificate a group's public and Flight SQL listeners present for the names of the host-name list: a browser or a Flight SQL client
/// that was told to trust it reaches any instance behind the group's name and is shown the same one. It is kept in the state, encrypted with the group's
/// key (<see cref="GroupSessionKey"/>): the first instance keeps the certificate it made there and every other instance serves that one. A certificate
/// from a file or the certificate store is the operator's to give every instance, and is not kept here. The management listener presents each
/// instance's suite certificate, which names the group, so nothing is shared for it.
/// </summary>
public sealed class GroupCertificate(StateDatabase state, GroupSessionKey key, string setting = GroupCertificate.PublicSetting) : ICertificateShare
{
    /// <summary>The group setting of the self-signed certificate the public and Flight SQL listeners serve for the names of the host-name list.</summary>
    public const string PublicSetting = "public-tls-certificate";

    /// <summary>
    /// Whether this instance serves the group's certificate: it holds the group's key. An instance that waits for the key from the console it joins at this
    /// start serves its own certificate until then; the console calls it back with that one pinned.
    /// </summary>
    public bool Enabled => key.Usable;

    /// <summary>
    /// The certificate to serve: the group's while it is not due for renewal; otherwise <paramref name="local"/>'s (this instance's own self-signed one, made or renewed by the caller), which becomes the group's unless
    /// another instance renewed it first, in which case that one is served.
    /// </summary>
    public X509Certificate2 Choose(Func<X509Certificate2> local, Func<X509Certificate2, bool> needsRenewal)
    {
        var settings = new GroupSettings(state);
        var stored = settings.Get(setting);
        if (stored is not null && Read(stored) is { } group && !needsRenewal(group)) return group;
        var mine = local();
        var ours = Write(mine);
        var written = settings.Put(setting, ours, stored);
        // another instance put its own there first: the group serves that one
        return written == ours || Read(written) is not { } theirs ? mine : theirs;
    }

    /// <summary>The setting the next certificate is kept in between a console's stage and its switch.</summary>
    public string NextSetting => setting + "-next";

    private string SettingOf(CertificateSlot slot) => slot == CertificateSlot.Next ? NextSetting : setting;

    public X509Certificate2? Get(CertificateSlot slot) => new GroupSettings(state).Get(SettingOf(slot)) is { Length: > 0 } stored ? Read(stored) : null;

    public X509Certificate2 Offer(CertificateSlot slot, X509Certificate2 certificate, X509Certificate2? replacing)
    {
        var settings = new GroupSettings(state);
        var name = SettingOf(slot);
        var ours = Write(certificate);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var stored = settings.Get(name);
            var held = stored is { Length: > 0 } ? Read(stored) : null;
            // another instance changed the slot since the caller looked: that one is kept
            if (held is not null && held.Thumbprint != replacing?.Thumbprint) return held;
            var written = settings.Put(name, ours, stored);
            if (written == ours) return certificate;
        }
        return Get(slot) ?? certificate;
    }

    public void Put(CertificateSlot slot, X509Certificate2 certificate) => Set(SettingOf(slot), Write(certificate));

    public void Clear(CertificateSlot slot) => Set(SettingOf(slot), "");

    private void Set(string name, string value)
    {
        var settings = new GroupSettings(state);
        for (var attempt = 0; attempt < 5; attempt++)
            if (settings.Put(name, value, settings.Get(name)) == value) return;
        throw new InvalidOperationException($"The group's setting {name} kept changing under this instance; the certificate was not kept.");
    }

    private X509Certificate2? Read(string stored)
    {
        try { return X509CertificateLoader.LoadPkcs12(key.Unprotect(Convert.FromBase64String(stored)), null, X509KeyStorageFlags.Exportable); }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or FormatException) { return null; }
    }

    private string Write(X509Certificate2 certificate) => Convert.ToBase64String(key.Protect(certificate.Export(X509ContentType.Pkcs12)));
}
