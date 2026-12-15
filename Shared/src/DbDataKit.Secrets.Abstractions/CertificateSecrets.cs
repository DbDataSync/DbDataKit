namespace DbDataKit.Secrets;

/// <summary>
/// The secrets a server keeps in its own store for the certificates it makes for itself: the password of each self-signed PFX. They belong to the server,
/// not to a connection or a person, so a server's secrets API neither lists, writes nor deletes them; the server's local <c>secret</c> command still shows them.
/// Design: docs/install.md#the-servers-own-certificate
/// </summary>
public static class CertificateSecrets
{
    /// <summary>The password of the server's own self-signed certificate: <c>dbdatakit:server:tls:pfx-password</c>.</summary>
    public static readonly SecretName Server = new("server", "tls", "pfx-password");

    /// <summary>The password of the self-signed certificate a Gateway serves for the names of its host-name list: <c>dbdatakit:server:tls:public-pfx-password</c>.</summary>
    public static readonly SecretName GatewayPublic = new("server", "tls", "public-pfx-password");

    /// <summary>Whether <paramref name="name"/> is a certificate password of the server (<c>dbdatakit:server:tls:...</c>).</summary>
    public static bool Holds(SecretName name) => name.Product == Server.Product && name.Kind == Server.Kind;
}
