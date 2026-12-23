namespace DbDataKit.Secrets;

/// <summary>
/// The secrets a service keeps in its own store for itself: the password of its state login (<c>dbdatakit:server:state:...</c>), the passwords of
/// the certificates it makes (<c>dbdatakit:server:tls:...</c>), the key of its suite certificate (<c>dbdatakit:server:trust:key</c>) and the keytabs of its Kerberos accounts (<c>dbdatakit:&lt;service&gt;:kerberos:...</c>,
/// made from a password by the Kerberos accounts call). They belong to the service, not to a connection or a person, so a service's secrets API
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

    /// <summary>
    /// The mark the host service writes into the store before it gives the state login a new password and deletes once the login and
    /// <see cref="StatePasswordName"/> hold the same one: while it is there, a change of the password was cut short and the host makes it again.
    /// It holds no password.
    /// </summary>
    public const string StatePasswordChangingName = StatePasswordName + "-changing";

    private const string StateKind = "state";
    private const string CertificateKind = "tls";
    private const string TrustKind = "trust";

    /// <summary>The kind of the secrets that hold a Kerberos account: <c>dbdatakit:&lt;service&gt;:kerberos:&lt;account&gt;:&lt;part&gt;</c>.</summary>
    public const string KerberosKind = "kerberos";

    /// <summary>Whether <paramref name="name"/> belongs to the service itself (<c>dbdatakit:server:state:...</c>, <c>dbdatakit:server:tls:...</c>, <c>dbdatakit:server:trust:...</c> or a Kerberos account's).</summary>
    public static bool Holds(SecretName name) =>
        (name.Product == StatePassword.Product && name.Kind is StateKind or CertificateKind or TrustKind) || name.Kind == KerberosKind;

    /// <summary>The sentence a secrets API answers a write or a delete of <paramref name="name"/> with: whose it is and the command that changes it.</summary>
    public static string HowToChange(SecretName name, string program) => name.Kind == KerberosKind
        ? $"{name} is part of the Kerberos account '{name.Name}', whose keytab the service makes from the account's password; change or remove it on the Kerberos accounts screen of this service in the console (PUT or DELETE /api/v1/kerberos/accounts/{name.Name})."
        : name.Kind == TrustKind
        ? $"{name} is the key of this service's suite certificate and is kept by the service; the console renews the certificate, and joining the console again makes a new key."
        : name.Kind == CertificateKind
        ? $"{name} is the password of this service's own certificate and is kept by the service; renew the certificate with '{program} cert renew' on its machine."
        : $"{name} is the password of this service's state login and is kept by the service; change it with 'dbdatakit state reset <service>' on the host, or '{program} secret set {name}' on the service's machine.";
}
