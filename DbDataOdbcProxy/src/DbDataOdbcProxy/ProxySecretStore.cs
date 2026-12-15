using System.Text;
using DbDataKit.Hosting.Startup;
using DbDataKit.Secrets.Store;

namespace DbDataOdbcProxy;

/// <summary>
/// The proxy's own encrypted secret store: <c>secrets/secrets.yaml</c> and its key ring in the data folder, the key protected with DPAPI for the machine
/// (or by the host service, when one runs the proxy). It holds the proxy's own secrets only, today the password of its certificate, which is among the
/// secrets a server keeps for itself (<see cref="DbDataKit.Secrets.ServerOwnedSecrets"/>); the proxy has no secrets API to list or change them.
/// Opened the first time a secret is needed, so a command that needs none makes no key.
/// Design: docs/odbc-proxy.md#its-folder
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Open hands the store it opened to its caller, who keeps it for the life of the process.")]
public sealed class ProxySecretStore(SuiteService service, string directory, Func<string, string?>? environment = null)
{
    private readonly object _gate = new();
    private EncryptedFileSecretStore? _store;

    /// <summary>The store, opened; throws what the open threw (the message names the file) when the proxy cannot keep a secret.</summary>
    public EncryptedFileSecretStore Open()
    {
        lock (_gate)
        {
            if (_store is not null) return _store;
            Directory.CreateDirectory(directory);
            // the purpose is the service's name, so the 64-bit and the 32-bit program never read each other's key
            var protector = DbDataKit.Secrets.Windows.KeyProtectors.ForService(Encoding.UTF8.GetBytes(service.WindowsName), environment);
            _store = new EncryptedFileSecretStore(SecretKeys.StoreDirectory(directory), SecretKeys.Open(directory, new SecretKeyOptions(), protector, environment));
            return _store;
        }
    }
}
