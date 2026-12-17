using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;

namespace DbDataKit.Hosting.Certificates;

/// <summary>
/// The password of a PFX a server makes for itself, kept in the server's own encrypted secret store and never in a file of its own or an environment
/// variable. The name asked for (<see cref="CertificateOptions.PasswordSecretName"/>, else <see cref="CertificateSecrets.Server"/>) is the secret's name in the store.
/// <para>The store is opened only when a password is asked for, so a command that finds no PFX makes no store and no key.</para>
/// Design: docs/install.md#the-servers-own-certificate
/// </summary>
public sealed class StoredPfxPassword(Func<EncryptedFileSecretStore> openStore)
    : ICertificateSecretSource
{
    public string GetOrCreatePassword(string name, Func<string> generate)
    {
        var secret = SecretName.Parse(name);
        var store = openStore();
        using (var held = store.TryResolveAsync(secret.ToRef()).AsTask().GetAwaiter().GetResult())
        {
            if (held is { IsEmpty: false }) return held.RevealString();
        }
        var made = generate();
        Write(store, secret, made);
        return made;
    }

    private static void Write(EncryptedFileSecretStore store, SecretName secret, string password)
    {
        using var value = SecretValue.From(password);
        store.SetAsync(secret, value).GetAwaiter().GetResult();
    }
}
