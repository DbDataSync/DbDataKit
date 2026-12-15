using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;

namespace DbDataKit.Hosting.Certificates;

/// <summary>
/// The password of a PFX a server makes for itself, kept in the server's own encrypted secret store and never in a file of its own or an environment
/// variable. The name asked for (<see cref="CertificateOptions.PasswordSecretName"/>, else <see cref="ServerCertificate"/>) is the secret's name in the store.
/// <para>
/// A server that kept the password in a file beside the PFX (<paramref name="legacyFile"/>) moves it on first use: the value the file holds is written
/// into the store, replacing what the store held under that name (the PFX on disk was written with the file's password), and the file is deleted. A file
/// that cannot be read (<paramref name="readLegacy"/> answers null) is deleted too; the PFX it protected then cannot be opened and the provider makes a new
/// one, as it does when the store has lost the password.
/// </para>
/// <para>The store is opened only when a password is asked for, so a command that finds no PFX makes no store and no key.</para>
/// Design: docs/install.md#the-servers-own-certificate
/// </summary>
public sealed class StoredPfxPassword(Func<EncryptedFileSecretStore> openStore, string? legacyFile = null, Func<string, string?>? readLegacy = null, Action<string>? log = null)
    : ICertificateSecretSource
{
    /// <summary>The secret that holds the password of a server's own self-signed certificate: <c>dbdatakit:server:tls:pfx-password</c>.</summary>
    public static readonly SecretName ServerCertificate = new("server", "tls", "pfx-password");

    /// <summary>Who uses <see cref="ServerCertificate"/>, as a server's secrets overview names it.</summary>
    public const string ServerCertificateUser = "the server's certificate";

    public string GetOrCreatePassword(string name, Func<string> generate)
    {
        var secret = SecretName.Parse(name);
        var store = openStore();
        if (MoveLegacy(store, secret) is { } moved) return moved;
        using (var held = store.TryResolveAsync(secret.ToRef()).AsTask().GetAwaiter().GetResult())
        {
            if (held is { IsEmpty: false }) return held.RevealString();
        }
        var made = generate();
        Write(store, secret, made);
        return made;
    }

    private string? MoveLegacy(EncryptedFileSecretStore store, SecretName secret)
    {
        if (legacyFile is null || !File.Exists(legacyFile)) return null;
        var value = (readLegacy ?? ReadPlain)(legacyFile);
        if (!string.IsNullOrEmpty(value)) Write(store, secret, value);
        File.Delete(legacyFile);
        log?.Invoke(string.IsNullOrEmpty(value)
            ? $"Deleted {legacyFile}: it could not be read, so the certificate it protected is made again."
            : $"Moved the certificate's password from {legacyFile} into the secret store ({secret}) and deleted the file.");
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static void Write(EncryptedFileSecretStore store, SecretName secret, string password)
    {
        using var value = SecretValue.From(password);
        store.SetAsync(secret, value).GetAwaiter().GetResult();
    }

    private static string? ReadPlain(string path) => File.ReadAllText(path).Trim();
}
