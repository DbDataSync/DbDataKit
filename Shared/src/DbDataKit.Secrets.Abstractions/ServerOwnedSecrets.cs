namespace DbDataKit.Secrets;

/// <summary>
/// The secrets a service keeps in its own store for itself: the password of its state login (<c>dbdatakit:server:state:...</c>) and the passwords of
/// the certificates it makes (<c>dbdatakit:server:tls:...</c>). They belong to the service, not to a connection or a person, so a service's secrets API
/// neither lists, writes nor deletes them, and its secrets overview leaves them out. The command that changes each is named by <see cref="HowToChange"/>;
/// the service's local <c>secret</c> command on its machine still lists and sets them.
/// Design: docs/install.md#the-servers-own-certificate
/// </summary>
public static class ServerOwnedSecrets
{
    /// <summary>The name of the password of the service's state login, which the host service stores (a constant, for patterns and the host's commands).</summary>
    public const string StatePasswordName = "dbdatakit:server:state:host";

    /// <summary>The password of the service's state login: <see cref="StatePasswordName"/>.</summary>
    public static readonly SecretName StatePassword = SecretName.Parse(StatePasswordName);

    private const string StateKind = "state";
    private const string CertificateKind = "tls";

    /// <summary>Whether <paramref name="name"/> belongs to the service itself (<c>dbdatakit:server:state:...</c> or <c>dbdatakit:server:tls:...</c>).</summary>
    public static bool Holds(SecretName name) =>
        name.Product == StatePassword.Product && name.Kind is StateKind or CertificateKind;

    /// <summary>The sentence a secrets API answers a write or a delete of <paramref name="name"/> with: whose it is and the command that changes it.</summary>
    public static string HowToChange(SecretName name, string program) => name.Kind == CertificateKind
        ? $"{name} is the password of this service's own certificate and is kept by the service; renew the certificate with '{program} cert renew' on its machine."
        : $"{name} is the password of this service's state login and is kept by the service; change it with 'dbdatakit state reset <service>' on the host, or '{program} secret set {name} --stdin' on the service's machine.";
}
