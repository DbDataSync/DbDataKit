using DbDataKit.Secrets.Store;

namespace DbDataKit.Secrets.Windows;

/// <summary>
/// How a service's key ring protects its keys at rest, chosen in one place for every store of the suite. In a container the host service started,
/// the host names its endpoint in <see cref="HostApiProtocol.VariableName"/>, and the keys are wrapped with the key the host gives that container
/// (<see cref="HostKeyProtector"/>, kind 4). Elsewhere: DPAPI for the machine on Windows, and a file only the service's account can read on other
/// systems (the key ring's default).
/// Design: docs/host-service.md#the-key-of-each-service
/// </summary>
public static class KeyProtectors
{
    /// <summary>The protector for a key ring whose purpose is <paramref name="purpose"/> (the product's DPAPI entropy), or null for the key ring's default.</summary>
    /// <param name="purpose">What the store is for; it is mixed into the key, so two stores of one service never share a key.</param>
    /// <param name="environment">Reads a variable; the process's environment by default.</param>
    public static IKeyProtector? ForService(byte[] purpose, Func<string, string?>? environment = null)
    {
        var endpoint = (environment ?? Environment.GetEnvironmentVariable)(HostApiProtocol.VariableName);
        if (!string.IsNullOrWhiteSpace(endpoint)) return new HostKeyProtector(endpoint, purpose);
        return OperatingSystem.IsWindows() ? new DpapiKeyProtector(purpose) : null;
    }
}
