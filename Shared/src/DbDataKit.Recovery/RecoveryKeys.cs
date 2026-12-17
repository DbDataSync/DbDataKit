namespace DbDataKit.Recovery;

/// <summary>
/// One kind of key or certificate the suite keeps: what it protects, where it is kept, who makes it, how it rotates and expires, what backs it up and
/// what losing it costs. The texts are Markdown sentences (backticks for commands and names); the console's Keys and certificates screen shows them,
/// and <c>docs/configuration.md</c> carries the same sentences under the heading <see cref="Title"/>, which a test holds to this definition.
/// Design: docs/configuration.md#keys-key-rings-and-certificates
/// </summary>
/// <param name="Id">The kind as a report names it, such as <c>service-key-ring</c>.</param>
/// <param name="Title">The heading of its section in <c>docs/configuration.md</c>.</param>
/// <param name="Protects">What it protects.</param>
/// <param name="Rotation">How it is rotated, or that it is not.</param>
/// <param name="Expiry">When it expires, or that it does not.</param>
/// <param name="BackedUpBy">What backs it up.</param>
/// <param name="Lost">What losing it costs, and the way back.</param>
public sealed record RecoveryKeyKind(string Id, string Title, string Protects, string Rotation, string Expiry, string BackedUpBy, string Lost);

/// <summary>Every kind of key and certificate, in the order <c>docs/configuration.md</c> lists them.</summary>
public static class RecoveryKeys
{
    public const string HostMasterKey = "host-master-key";
    public const string ServiceKeyRing = "service-key-ring";
    public const string ConsoleSigningKey = "console-signing-key";
    public const string ConsolePublisherKey = "console-publisher-key";
    public const string GroupKey = "group-key";
    public const string GatewayMaskKey = "gateway-mask-key";
    public const string ServiceCertificate = "service-certificate";
    public const string ConsoleDataProtection = "console-data-protection";
    public const string IdentityHomeSigningKeys = "identity-home-signing-keys";
    public const string StateLoginPassword = "state-login-password";

    /// <summary>Every kind, in the order of the docs.</summary>
    public static IReadOnlyList<RecoveryKeyKind> All { get; } =
    [
        new(HostMasterKey, "The host's master key",
            Protects: "every service's key ring in its volume, on a machine the host service runs. Each service's key is HKDF-SHA256 of the master key and the service's name, so one service's key tells nothing of another's.",
            Rotation: "`dbdatakit key rotate` makes a new master key and writes every service's key ring again under it.",
            Expiry: "never.",
            BackedUpBy: "`dbdatakit key export <file>`, made by hand and kept apart from its passphrase.",
            Lost: "no service's key ring opens, so every secret in every volume of the machine is lost with it: the state passwords, the certificates' passwords, the copies of the group keys and every secret stored on the service. The way back is `dbdatakit key import <file>` from an export. Without an export, each service's secrets are made or set again: `dbdatakit state reset <service>` for the state password, a new certificate and a new join for each service, and every stored secret entered again."),
        new(ServiceKeyRing, "A service's key ring",
            Protects: "the service's secret store, `secrets/secrets.yaml` in its volume, where every value is encrypted with AES-256-GCM.",
            Rotation: "`secret rotate-key` makes a new key and encrypts every value again under it.",
            Expiry: "never.",
            BackedUpBy: "under the host, the master key's export; without the host, `secret key-backup <file>`.",
            Lost: "every secret in the store is lost. Back it up with `secret key-backup <file>`, which seals the keys under a passphrase, and restore it with `secret key-restore <file>`. Under the host, the master key's export is the backup. What each lost secret costs is below: the state password is set again, the certificate is made again and the service joins again, which also gives it back its group's key."),
        new(ConsoleSigningKey, "The console's signing key",
            Protects: "who the console is to the servers it manages. The console signs each call's token with it, and each server checks the token against the public half it received when the console joined it.",
            Rotation: "`dbdatakit-console instance rotate-key` gives every server a new key and keeps the old one until each server holds the new one.",
            Expiry: "never.",
            BackedUpBy: "a copy of the console's volume, with its key ring.",
            Lost: "the console makes a new id and key at its next start, and every server refuses its calls. Each server joins again with a new command from the Add a server screen."),
        new(ConsolePublisherKey, "The console's publisher key",
            Protects: "the versions the console deploys. Each Runner and Gateway group trusts its public half and checks the signature of each version.",
            Rotation: "it is not rotated. An administrator revokes it on a group's Publishers page.",
            Expiry: "never.",
            BackedUpBy: "a copy of the console's volume, with its key ring.",
            Lost: "the console makes a new key and adds it to each group at its next start. Versions signed with the old key still verify."),
        new(GroupKey, "The group keys",
            Protects: "what a group keeps encrypted in its shared state: for a Gateway group (`dbdatakit:gateway:state:session-key`) its clients' sessions and secrets, its identity home's signing keys and the mask key; for a Runner group (`dbdatakit:runner:state:group-key`) the logins sent to the group.",
            Rotation: "it is not rotated.",
            Expiry: "never.",
            BackedUpBy: "the copy in the console's store, `dbdatakit:server:group-key:<instance id>`, and the copy in each instance's store.",
            Lost: "on one instance, the instance joins again and the console hands it the key. In the console only, the instances keep working; a Gateway instance that joins again sends its key and the console keeps it, but for a Runner group the console has no way to get it back, and a new instance's join is refused. Everywhere, what the group encrypted cannot be read: a Gateway group loses its sessions, its clients' secrets, its identity home's signing keys and the mask key, so every hashed mask changes, and a Runner group loses the logins sent to it."),
        new(GatewayMaskKey, "The Gateway's mask key",
            Protects: "nothing secret. It is the key of the keyed hash that masks a column with `mask: hash`, so every instance gives the same mask.",
            Rotation: "`dbdatakit-gateway access mask-key-rotate`, or `POST /api/v1/access/mask-key/rotate`, by an administrator. Every hashed mask then changes.",
            Expiry: "never.",
            BackedUpBy: "`state backup` of the Gateway, with the group's key.",
            Lost: "with the group's key. A new one is made, and every hashed mask changes."),
        new(ServiceCertificate, "Each service's own certificate",
            Protects: "the service's HTTPS listeners. The console pins each server's certificate when the server joins, and each joined server records the console's.",
            Rotation: "the console, the Runner and the Workspace make a new one at a start when fewer than 30 days remain or the machine's names changed; the Gateway does the same while it runs. `cert renew` makes a new one at once.",
            Expiry: "after 365 days.",
            BackedUpBy: "a copy of the service's volume, with its key ring.",
            Lost: "the service makes a new certificate, and the console's pin of it no longer matches, so the console's calls to it fail. Join the server again: make a new command on the Add a server screen and run it on the server."),
        new(ConsoleDataProtection, "The framework's key ring of the console",
            Protects: "the refresh tokens of people who signed in through an identity home.",
            Rotation: "it is not rotated.",
            Expiry: "never.",
            BackedUpBy: "a copy of the console's volume.",
            Lost: "each person signed in through the home signs in again."),
        new(IdentityHomeSigningKeys, "The identity home's signing keys",
            Protects: "the tokens the home issues. A console or an app that trusts the home checks them against the home's published keys.",
            Rotation: "it is not rotated.",
            Expiry: "never.",
            BackedUpBy: "in a Gateway's home, `state backup` with the group's key; in a home that runs on its own, `state backup` with a copy of its `dataprotection/` folder.",
            Lost: "a Gateway's home loses them with the group's key. A home that runs on its own loses them with `dataprotection/`, which `state backup` does not hold: the home does not start, and the suite has no way back. Back up that folder with the state."),
        new(StateLoginPassword, "The state login's password",
            Protects: "the service's login to its state database.",
            Rotation: "`dbdatakit state reset <service>` makes a new one under the host.",
            Expiry: "never.",
            BackedUpBy: "the service's key ring, with the rest of its store.",
            Lost: "`dbdatakit state reset <service>` makes a new one under the host. Without the host, set a new password on the login and store it with `<program> secret set dbdatakit:server:state:host --stdin`."),
    ];

    /// <summary>The kind <paramref name="id"/>, or null.</summary>
    public static RecoveryKeyKind? Find(string? id) => All.FirstOrDefault(k => k.Id == id);
}
