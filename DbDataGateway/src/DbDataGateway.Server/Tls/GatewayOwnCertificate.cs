using System.Security.Cryptography.X509Certificates;
using DbDataKit.Hosting.Certificates;

namespace DbDataGateway.Server.Tls;

/// <summary>
/// The Gateway's own certificate for its whole process: the one every listener presents when no host-name certificate is better, and the one a console
/// trusts on the management listener. It is made on first use (by the first listener or module that starts), loaded once, and renewed in place by the
/// shared management certificate (<see cref="ManagementCertificate"/>), so a renewal reaches every listener without a restart.
/// </summary>
public sealed class GatewayOwnCertificate
{
    private readonly Lazy<ManagementCertificate?> _management;

    /// <param name="create">Makes the management certificate from the Gateway's settings; returns null when TLS is off.</param>
    public GatewayOwnCertificate(Func<ManagementCertificate?> create) =>
        _management = new Lazy<ManagementCertificate?>(create, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>The management certificate; null when TLS is off.</summary>
    public ManagementCertificate? Management => _management.Value;

    /// <summary>The certificate presented now; null when TLS is off or it is not loaded yet.</summary>
    public X509Certificate2? Current => Management?.Current;

    /// <summary>
    /// The certificate presented, loaded at the first call. A self-signed certificate that is due is kept as it is: the console the Gateway joined renews it,
    /// and a Gateway that joined none renews it at the first check of its upkeep.
    /// </summary>
    public X509Certificate2? Load()
    {
        if (Management is not { } management) return null;
        return management.Current ?? management.Load(renewWhenDue: false);
    }
}
