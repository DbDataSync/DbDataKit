using System.Text;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;

namespace DbDataKit.Server;

/// <summary>The console's secrets: the shared encrypted store in its volume (<see cref="ConsoleSettings.VolumeOf"/>), where the key that signs for every server it manages is kept (never in a file a person edits, and never in a log).</summary>
public static class ConsoleSecrets
{
    public static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("DbDataKit");

    public static EncryptedFileSecretStore Open(string consoleDirectory, Func<string, string?>? environment = null)
    {
        var directory = Path.GetFullPath(ConsoleSettings.VolumeOf(consoleDirectory, environment));
        IKeyProtector? protector = DbDataKit.Secrets.Windows.KeyProtectors.ForService(DpapiEntropy, environment);
        return new EncryptedFileSecretStore(SecretKeys.StoreDirectory(directory), SecretKeys.Open(directory, new SecretKeyOptions(), protector, environment));
    }

    /// <summary>The secret the identity home gave this console's client (<see cref="IdentityHomeSettings.ClientSecretName"/>); null when none is stored.</summary>
    public static string? HomeClientSecret(string consoleDirectory, Func<string, string?>? environment = null)
    {
        using var value = Open(consoleDirectory, environment).TryResolveAsync(IdentityHomeSettings.ClientSecretName.ToRef()).GetAwaiter().GetResult();
        return value is null || value.IsEmpty ? null : value.RevealString();
    }
}
